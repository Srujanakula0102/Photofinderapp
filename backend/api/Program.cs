using System.Security.Cryptography;
using System.Text;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using System.Threading.RateLimiting;
using PhotosFinder.Api.Data;
using PhotosFinder.Api.Hubs;
using PhotosFinder.Api.Models;
using PhotosFinder.Api.Services;
using PhotosFinder.Api.Storage;
using SkiaSharp;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
builder.Services.AddSignalR();
builder.Services.AddDbContext<PhotosFinderDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("PhotosFinder")));
builder.Services.AddSingleton<LocalPhotoStorage>();
builder.Services.AddSingleton<CloudinarySettingsStore>();
builder.Services.AddSingleton<CloudinaryPhotoStorage>();
builder.Services.AddSingleton<IPhotoStorage, PhotoStorageRouter>();
builder.Services.AddHttpClient(nameof(CloudinaryPhotoStorage), client => client.Timeout = TimeSpan.FromMinutes(3));
builder.Services.AddHostedService<PhotoRetentionCleanupService>();
builder.Services.AddSingleton<PhotoImageProcessor>();
builder.Services.AddSingleton<PhotoStorageCleanupReporter>();
builder.Services.AddSingleton<FaceIndexProgressTracker>();
builder.Services.AddSingleton<PhotoFaceIndexingService>();
builder.Services.AddHostedService(serviceProvider => serviceProvider.GetRequiredService<PhotoFaceIndexingService>());
builder.Services.AddSingleton<CameraIngestionService>();
builder.Services.AddHostedService(serviceProvider => serviceProvider.GetRequiredService<CameraIngestionService>());
var aiBaseUrl = builder.Configuration["Ai:BaseUrl"];
builder.Services.AddHttpClient<FaceAiClient>(client =>
{
    if (Uri.TryCreate(aiBaseUrl, UriKind.Absolute, out var baseUri)) client.BaseAddress = baseUri;
    client.Timeout = TimeSpan.FromMinutes(3);
});
builder.Services.AddRateLimiter(options => options.AddPolicy("FaceSearch", context =>
    RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })));
builder.Services.AddRateLimiter(options => options.AddPolicy("PhotoUpload", context =>
    RateLimitPartition.GetFixedWindowLimiter(
        context.User.Identity?.Name ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })));
builder.Services.AddIdentityCore<ApplicationUser>(options =>
    {
        options.User.RequireUniqueEmail = true;
        options.Password.RequiredLength = 12;
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = true;
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddRoles<IdentityRole<Guid>>()
    .AddEntityFrameworkStores<PhotosFinderDbContext>()
    .AddSignInManager();
builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "PhotosFinder.Auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = true;
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
});
builder.Services.AddAuthorization(options => options.AddPolicy("Admin", policy => policy.RequireRole("Admin")));
builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");
var configuredFrontendOrigins = builder.Configuration.GetSection("Frontend:AllowedOrigins").Get<string[]>();
var frontendOrigins = configuredFrontendOrigins ?? (builder.Environment.IsDevelopment()
    ? ["http://localhost:5173", "https://localhost:5173"]
    : []);
builder.Services.AddCors(options => options.AddPolicy("Frontend", policy =>
{
    if (frontendOrigins.Length > 0) policy.WithOrigins(frontendOrigins);
    policy.AllowAnyHeader().AllowAnyMethod().AllowCredentials();
}));

var app = builder.Build();
app.UseCors("Frontend");
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.Use(async (context, next) =>
{
    // SignalR negotiation is a read-only protocol handshake over POST. It does not
    // mutate application state and its client cannot send the app's antiforgery token.
    if (HttpMethods.IsPost(context.Request.Method) && context.Request.Path.StartsWithSegments("/hubs/event/negotiate"))
    {
        await next();
        return;
    }

    if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method) ||
        HttpMethods.IsOptions(context.Request.Method) || HttpMethods.IsTrace(context.Request.Method))
    {
        await next();
        return;
    }

    try
    {
        await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context);
    }
    catch (AntiforgeryValidationException)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { message = "The security token is missing or expired. Refresh and try again." });
        return;
    }
    await next();
});

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

await InitializeDatabaseAsync(app);
await EnsureRolesAsync(app);
if (args.Length == 1 && string.Equals(args[0], "bootstrap-admin", StringComparison.OrdinalIgnoreCase))
{
    await BootstrapAdminAsync(app);
    return;
}
if (app.Environment.IsDevelopment())
{
    await SeedDevelopmentEventAsync(app);
    await BackfillDevelopmentVariantsAsync(app);
}

app.MapPut("/api/events/{eventId:guid}", async (
        Guid eventId, UpdateEventRequest request, PhotosFinderDbContext db, CancellationToken cancellationToken) =>
    {
        var eventItem = await db.Events.SingleOrDefaultAsync(e => e.Id == eventId, cancellationToken);
        if (eventItem is null) return Results.NotFound();
        var name = request.Name.Trim();
        if (name.Length is < 1 or > 160) return Results.BadRequest(new { message = "Event name must be 1 to 160 characters." });
        eventItem.Name = name;
        eventItem.Date = request.Date;
        eventItem.Location = string.IsNullOrWhiteSpace(request.Location) ? null : request.Location.Trim();
        await db.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
}).RequireAuthorization("Admin").WithName("UpdateEvent");

app.MapPost("/api/events/{eventId:guid}/positions", async (
        Guid eventId, CreatePositionRequest request, PhotosFinderDbContext db, CancellationToken cancellationToken) =>
    {
        if (!await db.Events.AnyAsync(e => e.Id == eventId, cancellationToken)) return Results.NotFound();
        var name = request.Name.Trim();
        if (name.Length is < 1 or > 96) return Results.BadRequest(new { message = "Position name must be 1 to 96 characters." });
        if (await db.Positions.AnyAsync(p => p.EventId == eventId && p.Name == name, cancellationToken))
            return Results.Conflict(new { message = "That position already exists." });
        var position = new Position
        {
            Id = Guid.NewGuid(), EventId = eventId, Name = name,
            StoragePrefix = $"events/{eventId:N}/{Guid.NewGuid():N}"
        };
        db.Positions.Add(position);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Created($"/api/events/{eventId}/positions/{position.Id}", new { position.Id, position.Name });
}).RequireAuthorization("Admin").WithName("CreateEventPosition");

app.MapGet("/api/auth/csrf", (HttpContext context, IAntiforgery antiforgery) =>
{
    var tokens = antiforgery.GetAndStoreTokens(context);
    return Results.Ok(new { token = tokens.RequestToken });
}).WithName("GetCsrfToken");

app.MapPost("/api/auth/login", async (
    LoginRequest request, SignInManager<ApplicationUser> signInManager, UserManager<ApplicationUser> userManager) =>
{
    var email = request.Email.Trim();
    var user = await userManager.FindByEmailAsync(email);
    if (user is null)
        return Results.Unauthorized();

    var result = await signInManager.PasswordSignInAsync(user, request.Password, isPersistent: false, lockoutOnFailure: true);
    if (!result.Succeeded)
        return Results.Unauthorized();

    var roles = await userManager.GetRolesAsync(user);
    return Results.Ok(new { user.Email, Roles = roles });
}).WithName("Login");

app.MapGet("/api/auth/me", async (HttpContext context, UserManager<ApplicationUser> userManager) =>
{
    var user = await userManager.GetUserAsync(context.User);
    if (user is null) return Results.Unauthorized();
    return Results.Ok(new { user.Email, Roles = await userManager.GetRolesAsync(user) });
}).RequireAuthorization().WithName("GetCurrentUser");

app.MapPost("/api/auth/logout", async (SignInManager<ApplicationUser> signInManager) =>
{
    await signInManager.SignOutAsync();
    return Results.NoContent();
}).RequireAuthorization().WithName("Logout");

app.MapPost("/api/admin/photographer-invitations", async (
    CreatePhotographerInvitationRequest request, HttpContext context, PhotosFinderDbContext db,
    UserManager<ApplicationUser> userManager, CancellationToken cancellationToken) =>
{
    var email = request.Email.Trim().ToLowerInvariant();
    if (email.Length > 256 || !new EmailAddressAttribute().IsValid(email))
        return Results.BadRequest(new { message = "Enter a valid email address." });
    if (await userManager.FindByEmailAsync(email) is not null)
        return Results.Conflict(new { message = "An account already exists for this email address." });

    var now = DateTimeOffset.UtcNow;
    if (await db.PhotographerInvitations.AnyAsync(i => i.Email == email && i.RedeemedAt == null && i.ExpiresAt > now, cancellationToken))
        return Results.Conflict(new { message = "An active invitation already exists for this email address." });

    var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    var invitation = new PhotographerInvitation
    {
        Id = Guid.NewGuid(), Email = email, TokenHash = tokenHash,
        CreatedAt = now, ExpiresAt = now.AddHours(24),
        CreatedByUserId = Guid.Parse(context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value)
    };
    db.PhotographerInvitations.Add(invitation);
    await db.SaveChangesAsync(cancellationToken);

    var frontendBaseUrl = app.Configuration["Frontend:BaseUrl"] ?? "http://localhost:5173";
    var inviteUrl = $"{frontendBaseUrl.TrimEnd('/')}/?invite={Uri.EscapeDataString(token)}";
    return Results.Created($"/api/admin/photographer-invitations/{invitation.Id}", new
    {
        invitation.Id, invitation.Email, invitation.ExpiresAt, InviteUrl = inviteUrl
    });
}).RequireAuthorization("Admin").WithName("CreatePhotographerInvitation");

app.MapPost("/api/auth/accept-invitation", async (
    AcceptPhotographerInvitationRequest request, PhotosFinderDbContext db,
    UserManager<ApplicationUser> userManager, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Token) || request.Token.Length > 128)
        return Results.BadRequest(new { message = "This invitation link is invalid or expired." });

    var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Token)));
    await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken);
    var now = DateTimeOffset.UtcNow;
    var invitation = await db.PhotographerInvitations.SingleOrDefaultAsync(
        i => i.TokenHash == tokenHash && i.RedeemedAt == null && i.ExpiresAt > now, cancellationToken);
    if (invitation is null)
        return Results.BadRequest(new { message = "This invitation link is invalid, expired, or has already been used." });

    var user = new ApplicationUser
    {
        Id = Guid.NewGuid(), Email = invitation.Email, UserName = invitation.Email,
        CreatedAt = now
    };
    var createResult = await userManager.CreateAsync(user, request.Password);
    if (!createResult.Succeeded)
        return Results.BadRequest(new { message = string.Join(" ", createResult.Errors.Select(error => error.Description)) });

    var roleResult = await userManager.AddToRoleAsync(user, "Photographer");
    if (!roleResult.Succeeded)
        return Results.Problem("The account could not be assigned the Photographer role.", statusCode: StatusCodes.Status500InternalServerError);

    invitation.RedeemedAt = now;
    await db.SaveChangesAsync(cancellationToken);
    await transaction.CommitAsync(cancellationToken);
    return Results.Ok(new { message = "Your Photographer account is ready. You can now sign in." });
}).WithName("AcceptPhotographerInvitation");

app.MapGet("/api/admin/photographers", async (UserManager<ApplicationUser> userManager) =>
{
    var photographers = await userManager.GetUsersInRoleAsync("Photographer");
    return Results.Ok(photographers.OrderBy(user => user.Email).Select(user => new { user.Id, user.Email }));
}).RequireAuthorization("Admin").WithName("GetPhotographers");

app.MapGet("/api/admin/events", async (PhotosFinderDbContext db, CancellationToken cancellationToken) =>
{
    var events = await db.Events.AsNoTracking()
        .Where(eventItem => eventItem.IsActive)
        .OrderByDescending(eventItem => eventItem.CreatedAt)
        .Select(eventItem => new
        {
            eventItem.Id, eventItem.Name, eventItem.Date, eventItem.Location, eventItem.PublicToken,
            eventItem.FaceSearchEnabled,
            PhotoCount = eventItem.Photos.Count
        }).ToListAsync(cancellationToken);
    return Results.Ok(events);
}).RequireAuthorization("Admin").WithName("GetAdminEvents");

app.MapDelete("/api/admin/events/{eventId:guid}", async (
    Guid eventId, PhotosFinderDbContext db, IPhotoStorage storage, CancellationToken cancellationToken) =>
{
    var eventItem = await db.Events.Include(item => item.Photos).Include(item => item.Positions)
        .SingleOrDefaultAsync(item => item.Id == eventId, cancellationToken);
    if (eventItem is null) return Results.NotFound(new { message = "This event was already removed or does not exist." });

    var cleanupIssues = await db.PhotoStorageCleanupIssues.Where(issue => issue.EventId == eventId)
        .ToListAsync(cancellationToken);
    try
    {
        foreach (var photo in eventItem.Photos)
        {
            if (!CloudinaryPhotoStorage.IsCloudinaryKey(photo.StorageKey))
            {
                await storage.DeleteAsync(storage.GetVariantKey(photo.StorageKey, eventId, photo.Id, "thumbnail-clean"), cancellationToken);
                await storage.DeleteAsync(storage.GetVariantKey(photo.StorageKey, eventId, photo.Id, "preview-clean"), cancellationToken);
                await storage.DeleteAsync(storage.GetVariantKey(photo.StorageKey, eventId, photo.Id, "thumbnail"), cancellationToken);
                await storage.DeleteAsync(storage.GetVariantKey(photo.StorageKey, eventId, photo.Id, "preview"), cancellationToken);
            }
            await storage.DeleteAsync(photo.StorageKey, cancellationToken);
        }
        foreach (var issue in cleanupIssues)
            await storage.DeleteAsync(issue.StorageKey, cancellationToken);
        if (eventItem.LogoUrl is not null)
            await storage.DeleteAsync(eventItem.LogoUrl, cancellationToken);

        db.PhotoStorageCleanupIssues.RemoveRange(cleanupIssues);
        db.Events.Remove(eventItem);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { deleted = true, photosDeleted = eventItem.Photos.Count, watermarkLogoDeleted = eventItem.LogoUrl is not null,
            message = "The event, its photos, generated previews, watermark logo, and face-search data were deleted." });
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
    catch (Exception exception)
    {
        return Results.Problem($"The event could not be fully removed: {exception.Message}. Some files may already be deleted; retry this action to finish cleanup.",
            statusCode: StatusCodes.Status500InternalServerError);
    }
}).RequireAuthorization("Admin").WithName("DeleteAdminEvent");

app.MapPost("/api/admin/events", async (
    HttpRequest httpRequest, PhotosFinderDbContext db, IPhotoStorage storage,
    CancellationToken cancellationToken) =>
{
    CreateEventRequest request;
    IFormFile? logoFile = null;
    IFormCollection? submittedForm = null;
    if (httpRequest.HasFormContentType)
    {
        submittedForm = await httpRequest.ReadFormAsync(cancellationToken);
        if (!DateOnly.TryParse(submittedForm["date"], out var date))
            return Results.BadRequest(new { message = "Choose a valid event date." });
        request = new CreateEventRequest(submittedForm["name"].ToString(), date, submittedForm["location"].ToString(),
            bool.TryParse(submittedForm["faceSearchEnabled"], out var faceSearchEnabled) && faceSearchEnabled);
        logoFile = submittedForm.Files.GetFile("logo");
    }
    else
    {
        var body = await httpRequest.ReadFromJsonAsync<CreateEventRequest>(cancellationToken);
        if (body is null) return Results.BadRequest(new { message = "Enter the event details." });
        request = body;
    }

    var name = request.Name?.Trim();
    if (string.IsNullOrWhiteSpace(name) || name.Length > 160)
        return Results.BadRequest(new { message = "Enter an event name between 1 and 160 characters." });
    var location = string.IsNullOrWhiteSpace(request.Location) ? null : request.Location.Trim();
    if (!string.IsNullOrEmpty(location) && location.Length > 256)
        return Results.BadRequest(new { message = "The location must be 256 characters or fewer." });

    var watermarkSize = submittedForm is null ? "medium" : submittedForm["watermarkSize"].ToString();
    var watermarkPosition = submittedForm is null ? "bottom-right" : submittedForm["watermarkPosition"].ToString();
    var watermarkOpacity = submittedForm is null || !int.TryParse(submittedForm["watermarkOpacity"], out var parsedOpacity) ? 80 : parsedOpacity;
    if (watermarkSize is not ("small" or "medium" or "large"))
        return Results.BadRequest(new { message = "Choose a watermark size: small, medium, or large." });
    if (watermarkPosition is not ("top-left" or "top-right" or "bottom-left" or "bottom-right"))
        return Results.BadRequest(new { message = "Choose one of the four watermark corner positions." });
    if (watermarkOpacity is < 10 or > 100)
        return Results.BadRequest(new { message = "Watermark opacity must be between 10% and 100%." });

    byte[]? logoBytes = null;
    string? logoExtension = null;
    if (logoFile is not null)
    {
        if (logoFile.Length is <= 0 or > 2 * 1024 * 1024)
            return Results.BadRequest(new { message = "The watermark logo must be smaller than 2 MB." });
        logoExtension = Path.GetExtension(logoFile.FileName).ToLowerInvariant();
        if (logoExtension is not (".png" or ".jpg" or ".jpeg"))
            return Results.BadRequest(new { message = "Upload a PNG or JPG logo. Transparent PNG is recommended." });
        await using var logoStream = logoFile.OpenReadStream();
        using var logoBuffer = new MemoryStream();
        await logoStream.CopyToAsync(logoBuffer, cancellationToken);
        logoBytes = logoBuffer.ToArray();
        using var decodedLogo = SKBitmap.Decode(logoBytes);
        if (decodedLogo is null || decodedLogo.Width < 1 || decodedLogo.Height < 1 || (long)decodedLogo.Width * decodedLogo.Height > 25_000_000)
            return Results.BadRequest(new { message = "The logo image is invalid or larger than 25 megapixels." });
    }

    var eventId = Guid.NewGuid();
    var publicToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    var eventItem = new Event
    {
        Id = eventId, Name = name, Date = request.Date, Location = location,
        PublicToken = publicToken, CreatedAt = DateTimeOffset.UtcNow,
        FaceSearchEnabled = request.FaceSearchEnabled,
        WatermarkEnabled = logoBytes is not null,
        WatermarkSize = watermarkSize,
        WatermarkPosition = watermarkPosition,
        WatermarkOpacity = watermarkOpacity,
        RetentionDays = 2, AutomaticPhotoDeletionEnabled = true
    };
    var defaultPosition = new Position
    {
        Id = Guid.NewGuid(), EventId = eventId, Name = "General",
        StoragePrefix = $"events/{eventId:N}/general"
    };
    if (logoBytes is not null)
    {
        await using var logoContent = new MemoryStream(logoBytes, writable: false);
        eventItem.LogoUrl = await storage.SaveAsync(eventId, Guid.NewGuid(), logoExtension!, logoContent, cancellationToken);
    }
    db.Events.Add(eventItem);
    db.Positions.Add(defaultPosition);
    try { await db.SaveChangesAsync(cancellationToken); }
    catch
    {
        if (eventItem.LogoUrl is not null) await storage.DeleteAsync(eventItem.LogoUrl, CancellationToken.None);
        throw;
    }
    return Results.Created($"/api/admin/events/{eventId}", new
    {
        eventItem.Id, eventItem.Name, eventItem.Date, eventItem.Location, eventItem.PublicToken, eventItem.FaceSearchEnabled,
        eventItem.WatermarkEnabled, WatermarkSize = eventItem.WatermarkSize, WatermarkPosition = eventItem.WatermarkPosition,
        WatermarkOpacity = eventItem.WatermarkOpacity,
        Positions = new[] { new { defaultPosition.Id, defaultPosition.Name } }, PhotoCount = 0
    });
}).DisableAntiforgery().RequireAuthorization("Admin").WithName("CreateAdminEvent");

app.MapGet("/api/admin/events/{eventId:guid}/watermark", async (
    Guid eventId, PhotosFinderDbContext db, CancellationToken cancellationToken) =>
{
    var settings = await db.Events.AsNoTracking()
        .Where(item => item.Id == eventId && item.IsActive)
        .Select(item => new
        {
            item.WatermarkEnabled,
            LogoUrl = item.LogoUrl == null ? null : $"/api/public/e/{item.PublicToken}/watermark-logo",
            item.WatermarkSize, item.WatermarkPosition, item.WatermarkOpacity
        }).SingleOrDefaultAsync(cancellationToken);
    return settings is null ? Results.NotFound() : Results.Ok(settings);
}).RequireAuthorization("Admin").WithName("GetAdminEventWatermarkSettings");

app.MapPut("/api/admin/events/{eventId:guid}/watermark", async (
    Guid eventId, HttpRequest request, PhotosFinderDbContext db, IPhotoStorage storage,
    PhotoStorageCleanupReporter cleanupReporter, ILoggerFactory loggerFactory, CancellationToken cancellationToken) =>
{
    if (!request.HasFormContentType)
        return Results.BadRequest(new { message = "Submit watermark settings as a form." });
    var form = await request.ReadFormAsync(cancellationToken);
    if (!int.TryParse(form["watermarkOpacity"], out var opacity) || opacity is < 10 or > 100)
        return Results.BadRequest(new { message = "Watermark opacity must be between 10% and 100%." });
    var size = form["watermarkSize"].ToString();
    var position = form["watermarkPosition"].ToString();
    if (size is not ("small" or "medium" or "large"))
        return Results.BadRequest(new { message = "Choose a watermark size: small, medium, or large." });
    if (position is not ("top-left" or "top-right" or "bottom-left" or "bottom-right"))
        return Results.BadRequest(new { message = "Choose one of the four watermark corner positions." });

    var logoFile = form.Files.GetFile("logo");
    var removeLogo = bool.TryParse(form["removeLogo"], out var removeValue) && removeValue;
    if (logoFile is not null && removeLogo)
        return Results.BadRequest(new { message = "Choose either a replacement logo or remove the current logo, not both." });

    var eventItem = await db.Events.SingleOrDefaultAsync(item => item.Id == eventId && item.IsActive, cancellationToken);
    if (eventItem is null) return Results.NotFound(new { message = "This event was already removed or does not exist." });

    string? replacementKey = null;
    if (logoFile is not null)
    {
        if (logoFile.Length is <= 0 or > 2 * 1024 * 1024)
            return Results.BadRequest(new { message = "The watermark logo must be smaller than 2 MB." });
        var extension = Path.GetExtension(logoFile.FileName).ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg"))
            return Results.BadRequest(new { message = "Upload a PNG or JPG logo. Transparent PNG is recommended." });
        await using var input = logoFile.OpenReadStream();
        using var logoBuffer = new MemoryStream();
        await input.CopyToAsync(logoBuffer, cancellationToken);
        var logoBytes = logoBuffer.ToArray();
        using var decodedLogo = SKBitmap.Decode(logoBytes);
        if (decodedLogo is null || decodedLogo.Width < 1 || decodedLogo.Height < 1 || (long)decodedLogo.Width * decodedLogo.Height > 25_000_000)
            return Results.BadRequest(new { message = "The logo image is invalid or larger than 25 megapixels." });
        await using var contents = new MemoryStream(logoBytes, writable: false);
        replacementKey = await storage.SaveAsync(eventId, Guid.NewGuid(), extension, contents, cancellationToken);
    }

    var oldLogoKey = eventItem.LogoUrl;
    eventItem.WatermarkSize = size;
    eventItem.WatermarkPosition = position;
    eventItem.WatermarkOpacity = opacity;
    if (removeLogo) eventItem.LogoUrl = null;
    else if (replacementKey is not null) eventItem.LogoUrl = replacementKey;
    eventItem.WatermarkEnabled = eventItem.LogoUrl is not null;

    try
    {
        await db.SaveChangesAsync(cancellationToken);
    }
    catch
    {
        if (replacementKey is not null)
            await cleanupReporter.CleanPartialUploadAsync(eventId, Guid.NewGuid(), "watermark-logo", [replacementKey]);
        throw;
    }

    var cleanupWarning = false;
    if (oldLogoKey is not null && oldLogoKey != eventItem.LogoUrl)
    {
        try { await storage.DeleteAsync(oldLogoKey, cancellationToken); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            cleanupWarning = true;
            loggerFactory.CreateLogger("WatermarkLogoCleanup").LogWarning(exception,
                "The watermark logo was updated for event {EventId}, but the previous logo {StorageKey} could not be deleted.", eventId, oldLogoKey);
            await cleanupReporter.CleanPartialUploadAsync(eventId, Guid.NewGuid(), "watermark-logo", [oldLogoKey]);
        }
    }

    return Results.Ok(new
    {
        watermarkEnabled = eventItem.WatermarkEnabled,
        logoUrl = eventItem.LogoUrl is null ? null : $"/api/public/e/{eventItem.PublicToken}/watermark-logo",
        watermarkSize = eventItem.WatermarkSize,
        watermarkPosition = eventItem.WatermarkPosition,
        watermarkOpacity = eventItem.WatermarkOpacity,
        message = cleanupWarning ? "Watermark settings were saved, but the previous logo file could not be removed." : "Watermark settings saved. Changes apply to the next guest download."
    });
}).DisableAntiforgery().RequireAuthorization("Admin").WithName("UpdateAdminEventWatermarkSettings");

app.MapPut("/api/admin/events/{eventId:guid}/face-search", async (
    Guid eventId, UpdateEventFaceSearchRequest request, PhotosFinderDbContext db,
    PhotoFaceIndexingService indexer, CancellationToken cancellationToken) =>
{
    var eventItem = await db.Events.SingleOrDefaultAsync(item => item.Id == eventId, cancellationToken);
    if (eventItem is null) return Results.NotFound();
    if (eventItem.FaceSearchEnabled == request.Enabled)
        return Results.Ok(new { enabled = eventItem.FaceSearchEnabled, queued = 0, removedFaces = 0 });

    eventItem.FaceSearchEnabled = request.Enabled;
    var removedFaces = 0;
    if (!request.Enabled)
    {
        var photos = await db.Photos.Where(photo => photo.EventId == eventId && photo.Status != PhotoStatus.DeletionPending).ToListAsync(cancellationToken);
        var embeddings = await db.PhotoFaceEmbeddings.Where(face => face.Photo.EventId == eventId).ToListAsync(cancellationToken);
        removedFaces = embeddings.Count;
        db.PhotoFaceEmbeddings.RemoveRange(embeddings);
        foreach (var photo in photos)
        {
            photo.Status = PhotoStatus.Uploaded;
            photo.IndexedAt = null;
        }
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { enabled = false, queued = 0, removedFaces });
    }

    await db.SaveChangesAsync(cancellationToken);
    var queued = await indexer.QueueEventAsync(eventId, cancellationToken);
    return Results.Ok(new { enabled = true, queued, removedFaces });
}).RequireAuthorization("Admin").WithName("UpdateEventFaceSearch");

app.MapGet("/api/admin/events/{eventId:guid}/photographer-assignments", async (
    Guid eventId, PhotosFinderDbContext db, CancellationToken cancellationToken) =>
{
    if (!await db.Events.AnyAsync(e => e.Id == eventId, cancellationToken)) return Results.NotFound();
    var assignments = await (
        from assignment in db.PhotographerPositionAssignments.AsNoTracking()
        join photographer in db.Users.AsNoTracking() on assignment.PhotographerUserId equals photographer.Id
        where assignment.Position.EventId == eventId
        orderby photographer.Email, assignment.Position.Name
        select new
        {
            assignment.Id, PhotographerId = photographer.Id, photographer.Email,
            assignment.PositionId, Position = assignment.Position.Name
        }).ToListAsync(cancellationToken);
    return Results.Ok(assignments);
}).RequireAuthorization("Admin").WithName("GetEventPhotographerAssignments");

app.MapPost("/api/admin/events/{eventId:guid}/photographer-assignments", async (
    Guid eventId, CreatePhotographerAssignmentRequest request, HttpContext context,
    PhotosFinderDbContext db, UserManager<ApplicationUser> userManager, CancellationToken cancellationToken) =>
{
    var photographer = await userManager.FindByIdAsync(request.PhotographerId.ToString());
    if (photographer is null || !await userManager.IsInRoleAsync(photographer, "Photographer"))
        return Results.BadRequest(new { message = "Choose an existing Photographer account." });
    if (!await db.Positions.AnyAsync(p => p.Id == request.PositionId && p.EventId == eventId, cancellationToken))
        return Results.BadRequest(new { message = "Choose a position belonging to this event." });
    if (await db.PhotographerPositionAssignments.AnyAsync(a => a.PhotographerUserId == request.PhotographerId && a.PositionId == request.PositionId, cancellationToken))
        return Results.Conflict(new { message = "This Photographer is already assigned to that position." });

    var assignedByUserId = Guid.Parse(context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
    var assignment = new PhotographerPositionAssignment
    {
        Id = Guid.NewGuid(), PhotographerUserId = request.PhotographerId,
        PositionId = request.PositionId, AssignedByUserId = assignedByUserId,
        AssignedAt = DateTimeOffset.UtcNow
    };
    db.PhotographerPositionAssignments.Add(assignment);
    await db.SaveChangesAsync(cancellationToken);
    return Results.Created($"/api/admin/photographer-assignments/{assignment.Id}", new { assignment.Id });
}).RequireAuthorization("Admin").WithName("AssignPhotographerToPosition");

app.MapDelete("/api/admin/photographer-assignments/{assignmentId:guid}", async (
    Guid assignmentId, PhotosFinderDbContext db, CancellationToken cancellationToken) =>
{
    var assignment = await db.PhotographerPositionAssignments.SingleOrDefaultAsync(a => a.Id == assignmentId, cancellationToken);
    if (assignment is null) return Results.NotFound();
    db.PhotographerPositionAssignments.Remove(assignment);
    await db.SaveChangesAsync(cancellationToken);
    return Results.NoContent();
}).RequireAuthorization("Admin").WithName("RemovePhotographerAssignment");

app.MapGet("/api/auth/photographer-assignments", async (
    HttpContext context, PhotosFinderDbContext db, CancellationToken cancellationToken) =>
{
    if (!Guid.TryParse(context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var userId))
        return Results.Unauthorized();
    if (!context.User.IsInRole("Photographer")) return Results.Forbid();
    var assignments = await db.PhotographerPositionAssignments.AsNoTracking()
        .Where(assignment => assignment.PhotographerUserId == userId && assignment.Position.Event.IsActive)
        .OrderBy(assignment => assignment.Position.Event.Name).ThenBy(assignment => assignment.Position.Name)
        .Select(assignment => new
        {
            EventId = assignment.Position.EventId, Event = assignment.Position.Event.Name,
            PositionId = assignment.PositionId, Position = assignment.Position.Name
        }).ToListAsync(cancellationToken);
    return Results.Ok(assignments);
}).RequireAuthorization().WithName("GetMyPhotographerAssignments");

app.MapGet("/api/auth/upload-targets", async (
    HttpContext context, PhotosFinderDbContext db, CancellationToken cancellationToken) =>
{
    if (context.User.IsInRole("Admin"))
    {
        var adminTargets = await db.Positions.AsNoTracking()
            .Where(position => position.Event.IsActive)
            .OrderBy(position => position.Event.Name).ThenBy(position => position.Name)
            .Select(position => new
            {
                EventId = position.EventId, Event = position.Event.Name,
                PositionId = position.Id, Position = position.Name
            }).ToListAsync(cancellationToken);
        return Results.Ok(adminTargets);
    }

    if (!Guid.TryParse(context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var userId) ||
        !context.User.IsInRole("Photographer"))
        return Results.Forbid();

    var photographerTargets = await db.PhotographerPositionAssignments.AsNoTracking()
        .Where(assignment => assignment.PhotographerUserId == userId && assignment.Position.Event.IsActive)
        .OrderBy(assignment => assignment.Position.Event.Name).ThenBy(assignment => assignment.Position.Name)
        .Select(assignment => new
        {
            EventId = assignment.Position.EventId, Event = assignment.Position.Event.Name,
            PositionId = assignment.PositionId, Position = assignment.Position.Name
        }).ToListAsync(cancellationToken);
    return Results.Ok(photographerTargets);
}).RequireAuthorization().WithName("GetMyUploadTargets");

app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));
app.MapHub<EventHub>("/hubs/event");

app.MapGet("/api/public/e/{token}", async (string token, PhotosFinderDbContext db) =>
{
    var item = await db.Events.AsNoTracking()
        .Where(e => e.PublicToken == token && e.IsActive)
        .Select(e => new
        {
            e.Id, e.Name, e.Type, e.Date, e.Location, e.BrandName,
            LogoUrl = e.LogoUrl == null ? null : $"/api/public/e/{e.PublicToken}/watermark-logo",
            e.PublicToken, e.FaceSearchEnabled, e.WatermarkEnabled, e.WatermarkSize, e.WatermarkPosition, e.WatermarkOpacity,
            Positions = e.Positions.OrderBy(p => p.Name).Select(p => new { p.Id, p.Name }).ToList(),
            PhotoCount = e.Photos.Count(p => p.Status == PhotoStatus.Indexed || p.Status == PhotoStatus.Uploaded || p.Status == PhotoStatus.FaceIndexFailed)
        }).SingleOrDefaultAsync();

    return item is null ? Results.NotFound() : Results.Ok(item);
}).WithName("GetPublicEvent");

app.MapGet("/api/public/e/{token}/watermark-logo", async (
    string token, PhotosFinderDbContext db, IPhotoStorage storage, CancellationToken cancellationToken) =>
{
    var logo = await db.Events.AsNoTracking()
        .Where(item => item.PublicToken == token && item.IsActive && item.WatermarkEnabled && item.LogoUrl != null)
        .Select(item => item.LogoUrl).SingleOrDefaultAsync(cancellationToken);
    if (logo is null) return Results.NotFound();
    var stream = await storage.OpenReadAsync(logo, cancellationToken);
    if (stream is null) return Results.NotFound();
    var contentType = logo.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
    return Results.File(stream, contentType, enableRangeProcessing: true);
}).WithName("GetPublicEventWatermarkLogo");

app.MapGet("/api/public/e/{token}/photos", async (
    string token, string? position, int? page, int? pageSize, PhotosFinderDbContext db) =>
{
    var eventItem = await db.Events.AsNoTracking()
        .Where(e => e.PublicToken == token && e.IsActive)
        .Select(e => new { e.Id, Positions = e.Positions.Select(p => new { p.Id, p.Name }) })
        .SingleOrDefaultAsync();
    if (eventItem is null) return Results.NotFound();

    var take = Math.Clamp(pageSize ?? 48, 1, 100);
    var currentPage = Math.Max(page ?? 1, 1);
    var query = db.Photos.AsNoTracking()
        .Where(p => p.EventId == eventItem.Id && (p.Status == PhotoStatus.Indexed || p.Status == PhotoStatus.Uploaded || p.Status == PhotoStatus.FaceIndexFailed));
    if (!string.IsNullOrWhiteSpace(position))
        query = query.Where(p => p.Position.Name == position);

    var total = await query.CountAsync();
    var photos = await query.OrderByDescending(p => p.UploadedAt)
        .Skip((currentPage - 1) * take).Take(take)
        .Select(p => new
        {
            p.Id, p.FileName, p.PositionId, Position = p.Position.Name, p.UploadedAt,
            Url = $"/api/public/e/{token}/photos/{p.Id}/original",
            ThumbnailUrl = $"/api/public/e/{token}/photos/{p.Id}/thumbnail",
            PreviewUrl = $"/api/public/e/{token}/photos/{p.Id}/preview"
        }).ToListAsync();

    return Results.Ok(new { page = currentPage, pageSize = take, total, photos });
}).WithName("GetPublicPhotos");

app.MapPost("/api/public/e/{token}/face-search", async (
    string token, HttpRequest request, PhotosFinderDbContext db,
    FaceAiClient faceAi, CancellationToken cancellationToken) =>
{
    var form = await request.ReadFormAsync(cancellationToken);
    var file = form.Files.GetFile("file");
    var consent = bool.TryParse(form["consent"], out var consentValue) && consentValue;
    if (!consent) return Results.BadRequest(new { message = "Please agree to the face-search privacy notice before searching." });
    if (file is null || file.Length is <= 0 or > 5 * 1024 * 1024)
        return Results.BadRequest(new { message = "Choose a JPG or PNG selfie up to 5 MB." });
    if (GetAllowedImageType(file.FileName) is null)
        return Results.BadRequest(new { message = "Only JPG, JPEG, and PNG images are supported." });
    var eventId = await db.Events.AsNoTracking()
        .Where(item => item.PublicToken == token && item.IsActive && item.FaceSearchEnabled)
        .Select(item => (Guid?)item.Id).SingleOrDefaultAsync(cancellationToken);
    if (eventId is null)
    {
        var eventExists = await db.Events.AnyAsync(item => item.PublicToken == token && item.IsActive, cancellationToken);
        return eventExists
            ? Results.Conflict(new { message = "Face search is turned off for this event. Browse the gallery to see all uploaded photos." })
            : Results.NotFound();
    }
    if (!faceAi.IsConfigured) return Results.Problem("The local face-processing service is not configured.", statusCode: 503);
    float[][] queryVectors;
    try
    {
        await using var stream = file.OpenReadStream();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        queryVectors = await faceAi.GetEmbeddingsAsync(buffer.ToArray(), cancellationToken);
    }
    catch (FaceAiException exception)
    {
        return Results.Problem("Face search is temporarily unavailable. Please try again later.", statusCode: exception.StatusCode);
    }
    catch (HttpRequestException)
    {
        return Results.Problem("Face search is temporarily unavailable. Start the local AI service and try again.", statusCode: 503);
    }
    if (queryVectors.Length == 0)
        return Results.BadRequest(new { message = "No clear face was found. Try a well-lit photo with one face looking toward the camera." });

    var candidates = await db.PhotoFaceEmbeddings.AsNoTracking()
        .Where(face => face.Photo.EventId == eventId.Value && (face.Photo.Status == PhotoStatus.Indexed || face.Photo.Status == PhotoStatus.Uploaded || face.Photo.Status == PhotoStatus.FaceIndexFailed))
        .Select(face => new { face.PhotoId, face.Photo.FileName, Position = face.Photo.Position.Name, face.Photo.UploadedAt, face.Vector })
        .ToListAsync(cancellationToken);
    if (candidates.Count == 0)
        return Results.Ok(new { matches = Array.Empty<object>(), indexed = false, message = "This event's photos have not been prepared for face search yet." });

    var matches = candidates
        .Select(candidate => new
        {
            candidate.PhotoId, candidate.FileName, candidate.Position,
            candidate.UploadedAt,
            Score = queryVectors.Max(query => CosineSimilarity(query, candidate.Vector))
        })
        .GroupBy(match => match.PhotoId)
        .Select(group => group.OrderByDescending(match => match.Score).First())
        .OrderByDescending(match => match.Score).Take(48)
        .Select(match => new
        {
            Id = match.PhotoId, FileName = match.FileName, match.Position, match.UploadedAt,
            Url = $"/api/public/e/{token}/photos/{match.PhotoId}/original",
            ThumbnailUrl = $"/api/public/e/{token}/photos/{match.PhotoId}/thumbnail",
            PreviewUrl = $"/api/public/e/{token}/photos/{match.PhotoId}/preview"
        }).ToList();
    return Results.Ok(new { matches, indexed = true });
}).DisableAntiforgery().RequireRateLimiting("FaceSearch").WithName("SearchEventPhotosByFace");

app.MapPost("/api/admin/events/{eventId:guid}/face-index", async (
    Guid eventId, PhotosFinderDbContext db, FaceAiClient faceAi, PhotoFaceIndexingService indexer,
    CancellationToken cancellationToken) =>
{
    if (!faceAi.IsConfigured) return Results.Problem("The local face-processing service is not configured.", statusCode: 503);
    if (!await db.Events.AnyAsync(item => item.Id == eventId && item.FaceSearchEnabled, cancellationToken))
        return Results.Conflict(new { message = "Face search is disabled for this event. Enable it in Admin → Event management to prepare photos." });
    var queued = await indexer.QueueEventAsync(eventId, cancellationToken);
    return Results.Ok(new { queued, message = queued == 0 ? "All uploaded photos have already been processed. New uploads will be indexed automatically." : $"Queued {queued} photos for face search. They will be processed in the background." });
}).RequireAuthorization("Admin").WithName("IndexEventPhotoFaces");

app.MapGet("/api/admin/events/{eventId:guid}/face-index/status", async (
    Guid eventId, PhotosFinderDbContext db, FaceIndexProgressTracker progressTracker,
    CancellationToken cancellationToken) =>
{
    if (!await db.Events.AnyAsync(item => item.Id == eventId, cancellationToken)) return Results.NotFound();
    var totalPhotos = await db.Photos.CountAsync(photo => photo.EventId == eventId &&
        (photo.Status == PhotoStatus.Indexed || photo.Status == PhotoStatus.Uploaded || photo.Status == PhotoStatus.FaceIndexFailed), cancellationToken);
    var photosWithFaces = await db.PhotoFaceEmbeddings.Where(face => face.Photo.EventId == eventId)
        .Select(face => face.PhotoId).Distinct().CountAsync(cancellationToken);
    var facesFound = await db.PhotoFaceEmbeddings.CountAsync(face => face.Photo.EventId == eventId, cancellationToken);
    var progress = progressTracker.Get(eventId);
    return Results.Ok(new
    {
        totalPhotos, photosWithFaces, facesFound,
        running = progress?.Running ?? await db.Photos.AnyAsync(photo => photo.EventId == eventId && (photo.Status == PhotoStatus.Uploaded || photo.Status == PhotoStatus.Processing), cancellationToken),
        processedPhotos = progress?.ProcessedPhotos ?? await db.Photos.CountAsync(photo => photo.EventId == eventId && (photo.Status == PhotoStatus.Indexed || photo.Status == PhotoStatus.FaceIndexFailed), cancellationToken),
        failedPhotos = progress?.FailedPhotos ?? await db.Photos.CountAsync(photo => photo.EventId == eventId && photo.Status == PhotoStatus.FaceIndexFailed, cancellationToken),
        lastError = progress?.LastError
    });
}).RequireAuthorization("Admin").WithName("GetEventFaceIndexStatus");

app.MapGet("/api/admin/events/{eventId:guid}/upload-status", async (
    Guid eventId, PhotosFinderDbContext db, CancellationToken cancellationToken) =>
{
    if (!await db.Events.AnyAsync(item => item.Id == eventId, cancellationToken)) return Results.NotFound();
    var counts = await db.Photos.AsNoTracking().Where(photo => photo.EventId == eventId)
        .GroupBy(photo => photo.Status).Select(group => new { Status = group.Key, Count = group.Count() })
        .ToDictionaryAsync(group => group.Status, group => group.Count, cancellationToken);
    int Count(PhotoStatus status) => counts.GetValueOrDefault(status);
    return Results.Ok(new
    {
        total = counts.Values.Sum(), pending = Count(PhotoStatus.Pending), uploaded = Count(PhotoStatus.Uploaded),
        processing = Count(PhotoStatus.Processing), indexed = Count(PhotoStatus.Indexed), failed = Count(PhotoStatus.Failed),
        faceIndexFailed = Count(PhotoStatus.FaceIndexFailed), deletionPending = Count(PhotoStatus.DeletionPending),
        readyForGuests = Count(PhotoStatus.Indexed) + Count(PhotoStatus.Uploaded) + Count(PhotoStatus.FaceIndexFailed)
    });
}).RequireAuthorization("Admin").WithName("GetEventUploadStatus");

app.MapGet("/api/admin/events/{eventId:guid}/photos", async (
    Guid eventId, int? page, int? pageSize, PhotosFinderDbContext db, CancellationToken cancellationToken) =>
{
    if (!await db.Events.AnyAsync(item => item.Id == eventId, cancellationToken)) return Results.NotFound();
    var currentPage = Math.Max(page ?? 1, 1);
    var take = Math.Clamp(pageSize ?? 48, 1, 100);
    var query = db.Photos.AsNoTracking().Where(photo => photo.EventId == eventId);
    var total = await query.CountAsync(cancellationToken);
    var photos = await query.OrderBy(photo => photo.Status == PhotoStatus.DeletionPending ? 0 : 1)
        .ThenByDescending(photo => photo.UploadedAt)
        .Skip((currentPage - 1) * take).Take(take)
        .Select(photo => new
        {
            photo.Id, photo.FileName, Position = photo.Position.Name, Status = photo.Status.ToString(), photo.UploadedAt,
            ThumbnailUrl = $"/api/admin/events/{eventId}/photos/{photo.Id}/thumbnail"
        }).ToListAsync(cancellationToken);
    return Results.Ok(new { page = currentPage, pageSize = take, total, photos });
}).RequireAuthorization("Admin").WithName("GetAdminEventPhotos");

app.MapGet("/api/admin/events/{eventId:guid}/photos/{photoId:guid}/thumbnail", async (
    Guid eventId, Guid photoId, PhotosFinderDbContext db, IPhotoStorage storage,
    PhotoImageProcessor imageProcessor, CancellationToken cancellationToken) =>
{
    var photo = await db.Photos.AsNoTracking().Where(item => item.Id == photoId && item.EventId == eventId)
        .Select(item => new
        {
            item.StorageKey, item.Event.WatermarkEnabled, item.Event.LogoUrl,
            item.Event.WatermarkSize, item.Event.WatermarkPosition
        }).SingleOrDefaultAsync(cancellationToken);
    if (photo is null) return Results.NotFound();
    var stream = await GetOrCreatePhotoVariantAsync(storage, imageProcessor, photo.StorageKey, eventId,
        photoId, "thumbnail-clean", cancellationToken);
    return stream is null ? Results.NotFound() : Results.File(stream, "image/jpeg");
}).RequireAuthorization("Admin").WithName("GetAdminPhotoThumbnail");

app.MapGet("/api/admin/storage/cloudinary", (CloudinarySettingsStore settings) => settings.GetSafeStatusAsync())
    .RequireAuthorization("Admin").WithName("GetCloudinaryStorageSettings");

app.MapPut("/api/admin/storage/cloudinary", async (
    UpdateCloudinarySettingsRequest request, CloudinarySettingsStore settings, CloudinaryPhotoStorage cloudinary,
    CancellationToken cancellationToken) =>
{
    try
    {
        var connectionError = await cloudinary.TestCredentialsAsync(new CloudinaryCredentials(request.CloudName.Trim(), request.ApiKey.Trim(), request.ApiSecret.Trim()), cancellationToken);
        if (connectionError is not null) return Results.BadRequest(new { message = connectionError });
        await settings.SaveAsync(request.CloudName, request.ApiKey, request.ApiSecret, cancellationToken);
        return Results.Ok(new { message = "Cloudinary connection verified and credentials saved securely. New uploads will use Cloudinary; existing photos remain in their current storage." });
    }
    catch (ArgumentException exception) { return Results.BadRequest(new { message = exception.Message }); }
}).RequireAuthorization("Admin").WithName("SaveCloudinaryStorageSettings");

app.MapGet("/api/admin/events/{eventId:guid}/retention", async (
    Guid eventId, PhotosFinderDbContext db, CancellationToken cancellationToken) =>
{
    var retention = await db.Events.AsNoTracking()
        .Where(item => item.Id == eventId)
        .Select(item => new { automaticDeletionEnabled = item.AutomaticPhotoDeletionEnabled, retentionDays = item.RetentionDays, eventDate = item.Date })
        .SingleOrDefaultAsync(cancellationToken);
    if (retention is null) return Results.NotFound();
    return Results.Ok(new
    {
        automaticDeletionEnabled = retention.automaticDeletionEnabled,
        retentionDays = retention.retentionDays,
        eventDate = retention.eventDate,
        scheduledDeletionDate = retention.eventDate.AddDays(retention.retentionDays + 1)
    });
}).RequireAuthorization("Admin").WithName("GetEventPhotoRetention");

app.MapPut("/api/admin/events/{eventId:guid}/retention", async (
    Guid eventId, UpdatePhotoRetentionRequest request, PhotosFinderDbContext db, CancellationToken cancellationToken) =>
{
    if (request.RetentionDays is not (2 or 3 or 4 or 7 or 14))
        return Results.BadRequest(new { message = "Choose to keep photos for 2, 3, 4, 7, or 14 days after the event." });
    var eventItem = await db.Events.SingleOrDefaultAsync(item => item.Id == eventId, cancellationToken);
    if (eventItem is null) return Results.NotFound();
    eventItem.RetentionDays = request.RetentionDays;
    eventItem.AutomaticPhotoDeletionEnabled = request.AutomaticDeletionEnabled;
    await db.SaveChangesAsync(cancellationToken);
    return Results.Ok(new
    {
        automaticDeletionEnabled = eventItem.AutomaticPhotoDeletionEnabled,
        retentionDays = eventItem.RetentionDays,
        eventDate = eventItem.Date,
        scheduledDeletionDate = eventItem.Date.AddDays(eventItem.RetentionDays + 1)
    });
}).RequireAuthorization("Admin").WithName("UpdateEventPhotoRetention");

if (app.Environment.IsDevelopment())
{
app.MapGet("/api/admin/camera-ingestion", (CameraIngestionService ingestion) => ingestion.GetStatus())
    .RequireAuthorization("Admin").WithName("GetCameraIngestionStatus");

app.MapPost("/api/admin/camera-ingestion/start", async (
    CameraIngestionStartRequest request, PhotosFinderDbContext db, CameraIngestionService ingestion,
    CancellationToken cancellationToken) =>
{
    var target = await db.Positions.AsNoTracking()
        .Where(item => item.Id == request.PositionId && item.EventId == request.EventId && item.Event.IsActive)
        .Select(item => new { EventName = item.Event.Name, PositionName = item.Name })
        .SingleOrDefaultAsync(cancellationToken);
    if (target is null)
        return Results.NotFound(new { message = "The selected position does not belong to this event." });
    try
    {
        ingestion.StartWatching(request.EventId, request.PositionId, target.EventName, target.PositionName);
        return Results.Ok(ingestion.GetStatus());
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
    {
        return Results.Problem($"Could not access the camera inbox folder: {exception.Message}", statusCode: 500);
    }
}).RequireAuthorization("Admin").WithName("StartCameraIngestion");

app.MapPost("/api/admin/camera-ingestion/stop", (CameraIngestionService ingestion) =>
{
    ingestion.StopWatching();
    return Results.Ok(ingestion.GetStatus());
}).RequireAuthorization("Admin").WithName("StopCameraIngestion");
}

app.MapGet("/api/admin/events/{eventId:guid}/storage-cleanup-issues", async (
    Guid eventId, PhotosFinderDbContext db, CancellationToken cancellationToken) =>
{
    if (!await db.Events.AnyAsync(item => item.Id == eventId, cancellationToken)) return Results.NotFound();
    var issues = await db.PhotoStorageCleanupIssues.AsNoTracking()
        .Where(issue => issue.EventId == eventId)
        .OrderBy(issue => issue.CreatedAt)
        .Select(issue => new { issue.Id, issue.PhotoId, issue.FileName, issue.StorageKey, issue.Error, issue.CreatedAt })
        .ToListAsync(cancellationToken);
    return Results.Ok(new { issues });
}).RequireAuthorization("Admin").WithName("GetPhotoStorageCleanupIssues");

app.MapPost("/api/admin/storage-cleanup-issues/{issueId:guid}/retry", async (
    Guid issueId, PhotosFinderDbContext db, IPhotoStorage storage, ILoggerFactory loggerFactory,
    CancellationToken cancellationToken) =>
{
    var issue = await db.PhotoStorageCleanupIssues.SingleOrDefaultAsync(item => item.Id == issueId, cancellationToken);
    if (issue is null) return Results.NotFound(new { message = "This cleanup item has already been removed or does not exist." });
    try
    {
        await storage.DeleteAsync(issue.StorageKey, cancellationToken);
        db.PhotoStorageCleanupIssues.Remove(issue);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { removed = true, fileName = issue.FileName, storageKey = issue.StorageKey });
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
    catch (Exception exception)
    {
        loggerFactory.CreateLogger("PhotoStorageCleanup").LogError(exception, "Admin retry could not remove stored object {StorageKey} for photo {PhotoId}.", issue.StorageKey, issue.PhotoId);
        return Results.Problem($"Could not remove the stored file for {issue.FileName}: {exception.Message}", statusCode: StatusCodes.Status500InternalServerError);
    }
}).RequireAuthorization("Admin").WithName("RetryPhotoStorageCleanup");

app.MapPost("/api/admin/events/{eventId:guid}/photos/delete", async (
    Guid eventId, DeleteEventPhotosRequest request, PhotosFinderDbContext db, IPhotoStorage storage,
    IServiceScopeFactory scopeFactory, ILoggerFactory loggerFactory, CancellationToken cancellationToken) =>
{
    var ids = request.PhotoIds?.Distinct().Take(101).ToArray() ?? [];
    if (!request.DeleteAll && (ids.Length < 1 || ids.Length > 100))
        return Results.BadRequest(new { message = "Select between 1 and 100 photos, or choose all event photos." });
    var photosQuery = db.Photos.AsNoTracking().Where(photo => photo.EventId == eventId);
    if (!request.DeleteAll) photosQuery = photosQuery.Where(photo => ids.Contains(photo.Id));
    var photoDetails = await photosQuery.Select(photo => new { photo.Id, photo.FileName }).ToListAsync(cancellationToken);
    if (photoDetails.Count == 0) return Results.NotFound(new { message = "No selected photos were found in this event." });
    var deleted = 0;
    var failed = new List<object>();
    var deletionLogger = loggerFactory.CreateLogger("PhotoDeletion");
    foreach (var photoDetail in photoDetails)
    {
        var photoId = photoDetail.Id;
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var photoDb = scope.ServiceProvider.GetRequiredService<PhotosFinderDbContext>();
            var photo = await photoDb.Photos.SingleOrDefaultAsync(value => value.Id == photoId && value.EventId == eventId, cancellationToken);
            if (photo is null) continue;

            // Hide the photo and remove search data first. If file deletion fails, it stays as a retryable tombstone.
            photo.Status = PhotoStatus.DeletionPending;
            var embeddings = await photoDb.PhotoFaceEmbeddings.Where(face => face.PhotoId == photo.Id).ToListAsync(cancellationToken);
            photoDb.PhotoFaceEmbeddings.RemoveRange(embeddings);
            await photoDb.SaveChangesAsync(cancellationToken);

            if (!CloudinaryPhotoStorage.IsCloudinaryKey(photo.StorageKey))
            {
                await storage.DeleteAsync(storage.GetVariantKey(photo.StorageKey, eventId, photo.Id, "preview"), cancellationToken);
                await storage.DeleteAsync(storage.GetVariantKey(photo.StorageKey, eventId, photo.Id, "thumbnail"), cancellationToken);
                await storage.DeleteAsync(storage.GetVariantKey(photo.StorageKey, eventId, photo.Id, "preview-clean"), cancellationToken);
                await storage.DeleteAsync(storage.GetVariantKey(photo.StorageKey, eventId, photo.Id, "thumbnail-clean"), cancellationToken);
            }
            await storage.DeleteAsync(photo.StorageKey, cancellationToken);
            photoDb.Photos.Remove(photo);
            await photoDb.SaveChangesAsync(cancellationToken);
            deleted++;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            deletionLogger.LogError(exception, "Photo deletion is incomplete for photo {PhotoId} ({FileName}) in event {EventId}. It is hidden from guests and can be retried.", photoId, photoDetail.FileName, eventId);
            failed.Add(new { id = photoId, fileName = photoDetail.FileName, error = exception.Message });
        }
    }
    deletionLogger.LogInformation("Admin photo deletion completed for event {EventId}: {DeletedCount} deleted, {FailedCount} pending retry.", eventId, deleted, failed.Count);
    return Results.Ok(new { deleted, failed, message = failed.Count == 0 ? "All selected photos and their face-search data were deleted." : "Some photos are hidden and their face-search data is removed, but file cleanup needs a retry." });
}).RequireAuthorization("Admin").WithName("DeleteSelectedEventPhotos");

app.MapGet("/api/public/e/{token}/photos/{photoId:guid}/original", async (
    string token, Guid photoId, PhotosFinderDbContext db, IPhotoStorage storage,
    PhotoImageProcessor imageProcessor, CancellationToken cancellationToken) =>
{
    var objectKey = await db.Photos.AsNoTracking()
        .Where(p => p.Id == photoId && p.Event.PublicToken == token && (p.Status == PhotoStatus.Indexed || p.Status == PhotoStatus.Uploaded || p.Status == PhotoStatus.FaceIndexFailed))
        .Select(p => new { p.StorageKey, p.ContentType, p.FileName, p.Event.WatermarkEnabled, p.Event.LogoUrl, p.Event.WatermarkSize, p.Event.WatermarkPosition, p.Event.WatermarkOpacity }).SingleOrDefaultAsync(cancellationToken);
    if (objectKey is null) return Results.NotFound();

    var stream = await storage.OpenReadAsync(objectKey.StorageKey);
    if (stream is null) return Results.NotFound();
    if (!objectKey.WatermarkEnabled || objectKey.LogoUrl is null)
        return Results.File(stream, objectKey.ContentType, enableRangeProcessing: true);
    await using (stream)
    {
        using var photoBuffer = new MemoryStream();
        await stream.CopyToAsync(photoBuffer, cancellationToken);
        await using var logoStream = await storage.OpenReadAsync(objectKey.LogoUrl, cancellationToken);
        if (logoStream is null) return Results.Problem("The event watermark logo could not be loaded.", statusCode: 503);
        using var logoBuffer = new MemoryStream();
        await logoStream.CopyToAsync(logoBuffer, cancellationToken);
        try
        {
        var watermarked = imageProcessor.ApplyWatermark(photoBuffer.ToArray(), logoBuffer.ToArray(), objectKey.WatermarkSize, objectKey.WatermarkPosition, objectKey.WatermarkOpacity, cancellationToken);
            var fileName = $"{Path.GetFileNameWithoutExtension(objectKey.FileName)}-watermarked.jpg";
            return Results.File(new MemoryStream(watermarked, writable: false), "image/jpeg", fileName);
        }
        catch (InvalidDataException exception)
        {
            return Results.Problem($"The photo could not be watermarked: {exception.Message}", statusCode: 422);
        }
    }
}).WithName("GetPublicPhotoOriginal");

app.MapGet("/api/public/e/{token}/photos/{photoId:guid}/{variant}", async (
    string token, Guid photoId, string variant, PhotosFinderDbContext db, IPhotoStorage storage,
    PhotoImageProcessor imageProcessor, CancellationToken cancellationToken) =>
{
    if (variant is not ("thumbnail" or "preview")) return Results.NotFound();
    var photo = await db.Photos.AsNoTracking()
        .Where(p => p.Id == photoId && p.Event.PublicToken == token && (p.Status == PhotoStatus.Indexed || p.Status == PhotoStatus.Uploaded || p.Status == PhotoStatus.FaceIndexFailed))
        .Select(p => new
        {
            p.EventId, p.StorageKey, p.Event.WatermarkEnabled, p.Event.LogoUrl,
            p.Event.WatermarkSize, p.Event.WatermarkPosition
        }).SingleOrDefaultAsync(cancellationToken);
    if (photo is null) return Results.NotFound();
    var stream = await GetOrCreatePhotoVariantAsync(storage, imageProcessor, photo.StorageKey,
        photo.EventId, photoId, $"{variant}-clean", cancellationToken);
    return stream is null ? Results.NotFound() : Results.File(stream, "image/jpeg", enableRangeProcessing: true);
}).WithName("GetPublicPhotoVariant");

// Browser and desktop uploader uploads are available in every environment.
// Authentication and event-position authorization are enforced below.
    app.MapPost("/api/events/{eventId:guid}/uploads", async (
        Guid eventId, Guid positionId, IFormFile? file, HttpContext context, PhotosFinderDbContext db,
        PhotoImageProcessor imageProcessor, IPhotoStorage storage, IHubContext<EventHub> eventHub,
        PhotoFaceIndexingService faceIndexer, PhotoStorageCleanupReporter cleanupReporter,
        CloudinarySettingsStore cloudinarySettings, ILoggerFactory loggerFactory, CancellationToken cancellationToken) =>
    {
        Guid? uploaderId = null;
        if (!context.User.IsInRole("Admin"))
        {
            if (!Guid.TryParse(context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var photographerId) ||
                !context.User.IsInRole("Photographer") ||
                !await db.PhotographerPositionAssignments.AnyAsync(
                    assignment => assignment.PhotographerUserId == photographerId && assignment.PositionId == positionId && assignment.Position.EventId == eventId,
                    cancellationToken))
                return Results.Forbid();
            uploaderId = photographerId;
        }

        if (file is null || file.Length == 0) return Results.BadRequest(new { message = "Choose an image to upload." });
        if (file.Length > 25 * 1024 * 1024) return Results.BadRequest(new { message = "Each image must be 25 MB or smaller." });
        var cloudinaryConfigured = await cloudinarySettings.GetAsync(cancellationToken) is not null;
        if (!app.Environment.IsDevelopment() && !cloudinaryConfigured)
            return Results.Problem("Production photo storage is not configured. Ask the Admin to verify Cloudinary in Photo controls before uploading.", statusCode: 503);
        if (cloudinaryConfigured && file.Length > 10 * 1024 * 1024)
            return Results.BadRequest(new { message = "Cloudinary Free accepts images up to 10 MB. Choose a smaller JPG or PNG image." });

        if (GetAllowedImageType(file.FileName) is null)
            return Results.BadRequest(new { message = "Only JPG, JPEG, and PNG images are supported." });

        var position = await db.Positions.AsNoTracking()
            .Where(p => p.Id == positionId && p.EventId == eventId && p.Event.IsActive)
            .Select(p => new { p.Id, p.EventId }).SingleOrDefaultAsync(cancellationToken);
        if (position is null) return Results.NotFound(new { message = "The selected event position was not found." });

        await using var requestStream = file.OpenReadStream();
        using var uploadBuffer = new MemoryStream();
        await requestStream.CopyToAsync(uploadBuffer, cancellationToken);
        var contents = uploadBuffer.ToArray();
        var signature = new byte[8];
        var signatureLength = Math.Min(contents.Length, signature.Length);
        contents.AsSpan(0, signatureLength).CopyTo(signature);
        var isPng = signatureLength >= 8 && signature.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var isJpeg = signatureLength >= 3 && signature[0] == 0xff && signature[1] == 0xd8 && signature[2] == 0xff;
        var detectedType = isPng ? (Extension: ".png", ContentType: "image/png")
            : isJpeg ? (Extension: ".jpg", ContentType: "image/jpeg")
            : ((string Extension, string ContentType)?)null;
        if (detectedType is null)
            return Results.BadRequest(new { message = "This file is not a valid JPG or PNG image. Export it as JPG or PNG and try again." });
        var eventWatermark = await db.Events.AsNoTracking()
            .Where(item => item.Id == eventId)
            .Select(item => new { item.WatermarkEnabled, item.LogoUrl, item.WatermarkSize, item.WatermarkPosition })
            .SingleAsync(cancellationToken);
        if (eventWatermark.WatermarkEnabled)
        {
            if (eventWatermark.LogoUrl is null)
                return Results.Conflict(new { message = "Watermarking is enabled but this event has no logo. Upload a logo in event settings before adding photos." });
            await using var logoStream = await storage.OpenReadAsync(eventWatermark.LogoUrl, cancellationToken);
            if (logoStream is null) return Results.Problem("The event watermark logo could not be loaded from photo storage.", statusCode: 503);
        }
        (byte[] Thumbnail, byte[] Preview, int Width, int Height) variants;
        try
        {
            variants = imageProcessor.CreateVariants(contents, cancellationToken);
        }
        catch (InvalidDataException)
        {
            return Results.BadRequest(new { message = "This image could not be decoded or has unsupported dimensions." });
        }
        if (cloudinaryConfigured && (long)variants.Width * variants.Height > 25_000_000)
            return Results.BadRequest(new { message = "Cloudinary Free accepts images up to 25 megapixels. Resize this image and upload it again." });
        var sha256 = Convert.ToHexString(SHA256.HashData(contents));
        var duplicate = await db.Photos.AnyAsync(p => p.EventId == eventId && p.Sha256 == sha256, cancellationToken);
        if (duplicate) return Results.Conflict(new { message = "This photo has already been uploaded to the event." });

        var id = Guid.NewGuid();
        string? storageKey = null;
        var photo = new Photo
        {
            Id = id, EventId = eventId, PositionId = positionId, PhotographerId = uploaderId, FileName = Path.GetFileName(file.FileName),
            Sha256 = sha256, StorageKey = cloudinaryConfigured
                ? CloudinaryPhotoStorage.MakeKey($"events/{eventId:N}/originals/{id:N}", detectedType.Value.Extension)
                : $"events/{eventId:N}/originals/{id:N}{detectedType.Value.Extension}", ContentType = detectedType.Value.ContentType,
            Width = variants.Width, Height = variants.Height, Status = PhotoStatus.Uploaded, UploadedAt = DateTimeOffset.UtcNow
        };
        try
        {
            await using (var originalContents = new MemoryStream(contents, writable: false))
                storageKey = await storage.SaveAsync(eventId, id, detectedType.Value.Extension, originalContents, cancellationToken);
            await using (var thumbnail = new MemoryStream(variants.Thumbnail, writable: false))
            await storage.SaveVariantAsync(storageKey!, eventId, id, "thumbnail-clean", thumbnail, cancellationToken);
            await using (var preview = new MemoryStream(variants.Preview, writable: false))
            await storage.SaveVariantAsync(storageKey!, eventId, id, "preview-clean", preview, cancellationToken);
        }
        catch
        {
            var cleanupOriginalKey = storageKey ?? photo.StorageKey;
            await cleanupReporter.CleanPartialUploadAsync(eventId, id, photo.FileName,
            [cleanupOriginalKey,
                storage.GetVariantKey(cleanupOriginalKey, eventId, id, "thumbnail"),
                storage.GetVariantKey(cleanupOriginalKey, eventId, id, "preview"),
                storage.GetVariantKey(cleanupOriginalKey, eventId, id, "thumbnail-clean"),
                storage.GetVariantKey(cleanupOriginalKey, eventId, id, "preview-clean")]);
            throw;
        }
        photo.StorageKey = storageKey!;
        db.Photos.Add(photo);
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (Exception saveException)
        {
            db.Entry(photo).State = EntityState.Detached;
            bool photoWasSaved;
            try { photoWasSaved = await db.Photos.AsNoTracking().AnyAsync(item => item.Id == id, CancellationToken.None); }
            catch (Exception verifyException)
            {
                loggerFactory.CreateLogger("PhotoUploadCleanup").LogError(verifyException, "Could not determine whether photo {PhotoId} was committed after a database error. Preserving its storage objects to avoid breaking a possibly saved photo.", id);
                throw;
            }

            if (photoWasSaved)
            {
                loggerFactory.CreateLogger("PhotoUploadCleanup").LogWarning(saveException, "Photo {PhotoId} was saved even though the upload database call reported an error; keeping its stored image files.", id);
            }
            else
            {
                await cleanupReporter.CleanPartialUploadAsync(eventId, id, photo.FileName,
                    [storageKey!, storage.GetVariantKey(storageKey!, eventId, id, "thumbnail"), storage.GetVariantKey(storageKey!, eventId, id, "preview"),
                        storage.GetVariantKey(storageKey!, eventId, id, "thumbnail-clean"), storage.GetVariantKey(storageKey!, eventId, id, "preview-clean")]);
                throw;
            }
        }
        var eventSettings = await db.Events.Where(e => e.Id == eventId)
            .Select(e => new { e.PublicToken, e.FaceSearchEnabled }).SingleAsync(cancellationToken);
        if (eventSettings.FaceSearchEnabled) faceIndexer.QueuePhoto(eventId, photo.Id);
        var publicToken = eventSettings.PublicToken;
        var positionName = await db.Positions.Where(p => p.Id == positionId).Select(p => p.Name).SingleAsync(cancellationToken);
        var photoEvent = new
        {
            photo.Id, photo.FileName, Position = positionName, photo.UploadedAt,
            Url = $"/api/public/e/{publicToken}/photos/{id}/original",
            ThumbnailUrl = $"/api/public/e/{publicToken}/photos/{id}/thumbnail",
            PreviewUrl = $"/api/public/e/{publicToken}/photos/{id}/preview"
        };
        await eventHub.Clients.Group(EventHub.GroupName(eventId)).SendAsync("PhotoAdded", photoEvent, cancellationToken);
        return Results.Created($"/api/public/e/{publicToken}/photos/{id}/original", new
        {
            photo.Id, photo.FileName, Position = positionName,
            photo.UploadedAt, Url = $"/api/public/e/{publicToken}/photos/{id}/original",
            ThumbnailUrl = $"/api/public/e/{publicToken}/photos/{id}/thumbnail",
            PreviewUrl = $"/api/public/e/{publicToken}/photos/{id}/preview"
        });
}).DisableAntiforgery().RequireAuthorization().RequireRateLimiting("PhotoUpload").WithName("UploadPhoto");

app.Run();

static (string Extension, string ContentType)? GetAllowedImageType(string fileName) =>
    Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => (".jpg", "image/jpeg"),
        ".png" => (".png", "image/png"),
        _ => null
    };

static double CosineSimilarity(float[] left, float[] right)
{
    if (left.Length != right.Length || left.Length == 0) return -1;
    double dot = 0, leftNorm = 0, rightNorm = 0;
    for (var index = 0; index < left.Length; index++)
    {
        dot += left[index] * right[index];
        leftNorm += left[index] * left[index];
        rightNorm += right[index] * right[index];
    }
    return leftNorm == 0 || rightNorm == 0 ? -1 : dot / Math.Sqrt(leftNorm * rightNorm);
}

static async Task SeedDevelopmentEventAsync(WebApplication app)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<PhotosFinderDbContext>();
    if (await db.Events.AnyAsync()) return;
    var eventId = Guid.Parse("c92c66c7-1faa-4c46-8ee6-66c80919a417");
    db.Events.Add(new Event
    {
        Id = eventId, Name = "Sofia & James", Type = "Wedding", Date = new DateOnly(2026, 9, 14),
        Location = "The Glasshouse, New York", PublicToken = "demo", RetentionDays = 2,
        BrandName = "momento", IsActive = true, CreatedAt = DateTimeOffset.UtcNow,
        Positions = new[] { "Ceremony", "Garden", "Dinner", "Dance floor" }.Select(name => new Position
        {
            Id = Guid.NewGuid(), EventId = eventId, Name = name, StoragePrefix = $"events/{eventId:N}/{name.ToLowerInvariant().Replace(' ', '-')}"
        }).ToList()
    });
    await db.SaveChangesAsync();
}

static async Task InitializeDatabaseAsync(WebApplication app)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<PhotosFinderDbContext>();
    var connection = db.Database.GetDbConnection();
    await connection.OpenAsync();
    try
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT to_regclass('public.\"Events\"') IS NOT NULL, to_regclass('public.\"Positions\"') IS NOT NULL, to_regclass('public.\"Photos\"') IS NOT NULL, to_regclass('public.\"__EFMigrationsHistory\"') IS NOT NULL";
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        var eventsExists = reader.GetBoolean(0);
        var positionsExist = reader.GetBoolean(1);
        var photosExist = reader.GetBoolean(2);
        var historyExists = reader.GetBoolean(3);
        await reader.DisposeAsync();

        if (eventsExists || positionsExist || photosExist)
        {
            if (!(eventsExists && positionsExist && photosExist))
                throw new InvalidOperationException("The database has a partial PhotosFinder schema. Back it up and repair it before starting the API.");
            if (!historyExists)
            {
                await using var baseline = connection.CreateCommand();
                baseline.CommandText = "CREATE TABLE \"__EFMigrationsHistory\" (\"MigrationId\" character varying(150) NOT NULL, \"ProductVersion\" character varying(32) NOT NULL, CONSTRAINT \"PK___EFMigrationsHistory\" PRIMARY KEY (\"MigrationId\")); INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ('20261010173319_InitialSchema', '10.0.12');";
                await baseline.ExecuteNonQueryAsync();
            }
        }
    }
    finally
    {
        await connection.CloseAsync();
    }
    await db.Database.MigrateAsync();
}

static async Task BackfillDevelopmentVariantsAsync(WebApplication app)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<PhotosFinderDbContext>();
    var storage = scope.ServiceProvider.GetRequiredService<IPhotoStorage>();
    var processor = scope.ServiceProvider.GetRequiredService<PhotoImageProcessor>();
    var existingPhotos = await db.Photos.AsNoTracking()
        .Where(photo => photo.Status == PhotoStatus.Indexed)
        .Select(photo => new { photo.Id, photo.EventId, photo.StorageKey })
        .ToListAsync();

    foreach (var photo in existingPhotos)
    {
        var thumbnailKey = storage.GetVariantKey(photo.StorageKey, photo.EventId, photo.Id, "thumbnail");
        if (await storage.OpenReadAsync(thumbnailKey) is { } alreadyCreated)
        {
            await alreadyCreated.DisposeAsync();
            continue;
        }

        await using var original = await storage.OpenReadAsync(photo.StorageKey);
        if (original is null) continue;
        try
        {
            using var buffer = new MemoryStream();
            await original.CopyToAsync(buffer);
            var variants = processor.CreateVariants(buffer.ToArray(), CancellationToken.None);
            await using var thumbnail = new MemoryStream(variants.Thumbnail, writable: false);
            await storage.SaveVariantAsync(photo.StorageKey, photo.EventId, photo.Id, "thumbnail-clean", thumbnail, CancellationToken.None);
            await using var preview = new MemoryStream(variants.Preview, writable: false);
            await storage.SaveVariantAsync(photo.StorageKey, photo.EventId, photo.Id, "preview-clean", preview, CancellationToken.None);
        }
        catch (InvalidDataException exception)
        {
            app.Logger.LogWarning(exception, "Could not create image variants for existing photo {PhotoId}.", photo.Id);
        }
    }
}

static async Task<Stream?> GetOrCreatePhotoVariantAsync(
    IPhotoStorage storage, PhotoImageProcessor imageProcessor, string storageKey,
    Guid eventId, Guid photoId, string variant, CancellationToken cancellationToken)
{
    var variantKey = storage.GetVariantKey(storageKey, eventId, photoId, variant);
    var existing = await storage.OpenReadAsync(variantKey, cancellationToken);
    if (existing is not null) return existing;

    await using var original = await storage.OpenReadAsync(storageKey, cancellationToken);
    if (original is null) return null;
    using var originalBuffer = new MemoryStream();
    await original.CopyToAsync(originalBuffer, cancellationToken);

    var variants = imageProcessor.CreateVariants(originalBuffer.ToArray(), cancellationToken);
    var generated = variant.StartsWith("thumbnail", StringComparison.Ordinal) ? variants.Thumbnail : variants.Preview;
    try
    {
        await using var generatedStream = new MemoryStream(generated, writable: false);
        await storage.SaveVariantAsync(storageKey, eventId, photoId, variant, generatedStream,
            cancellationToken);
    }
    catch (IOException)
    {
        // A missing Cloudinary derivative should not keep the guest gallery from showing the
        // image. Return the generated bytes now; a later request can try saving it again.
    }

    return new MemoryStream(generated, writable: false);
}

static async Task EnsureRolesAsync(WebApplication app)
{
    using var scope = app.Services.CreateScope();
    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
    foreach (var roleName in new[] { "Admin", "Photographer" })
    {
        if (await roleManager.RoleExistsAsync(roleName)) continue;
        var result = await roleManager.CreateAsync(new IdentityRole<Guid>(roleName));
        if (!result.Succeeded)
            throw new InvalidOperationException($"Could not create the {roleName} role: {string.Join("; ", result.Errors.Select(error => error.Description))}");
    }
}

static async Task BootstrapAdminAsync(WebApplication app)
{
    using var scope = app.Services.CreateScope();
    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
    var admins = await userManager.GetUsersInRoleAsync("Admin");
    if (admins.Count > 0)
    {
        Console.Error.WriteLine("An Admin account already exists. Bootstrap was not run.");
        Environment.ExitCode = 1;
        return;
    }

    Console.Write("First Admin email: ");
    var email = Console.ReadLine()?.Trim();
    if (string.IsNullOrWhiteSpace(email))
    {
        Console.Error.WriteLine("An email address is required.");
        Environment.ExitCode = 1;
        return;
    }

    var password = ReadSecret("Password (12+ characters, upper/lowercase, number and symbol): ");
    var confirmation = ReadSecret("Confirm password: ");
    if (!string.Equals(password, confirmation, StringComparison.Ordinal))
    {
        Console.Error.WriteLine("The passwords did not match. No account was created.");
        Environment.ExitCode = 1;
        return;
    }

    var user = new ApplicationUser
    {
        Id = Guid.NewGuid(),
        Email = email,
        UserName = email,
        EmailConfirmed = true,
        CreatedAt = DateTimeOffset.UtcNow
    };
    var createResult = await userManager.CreateAsync(user, password);
    if (!createResult.Succeeded)
    {
        Console.Error.WriteLine(string.Join(Environment.NewLine, createResult.Errors.Select(error => error.Description)));
        Environment.ExitCode = 1;
        return;
    }

    var roleResult = await userManager.AddToRoleAsync(user, "Admin");
    if (!roleResult.Succeeded)
    {
        await userManager.DeleteAsync(user);
        Console.Error.WriteLine(string.Join(Environment.NewLine, roleResult.Errors.Select(error => error.Description)));
        Environment.ExitCode = 1;
        return;
    }

    Console.WriteLine($"Admin account created for {email}. You can now sign in from the Organizer button.");
}

static string ReadSecret(string prompt)
{
    Console.Write(prompt);
    var password = new System.Text.StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) break;
        if (key.Key == ConsoleKey.Backspace)
        {
            if (password.Length > 0) password.Length--;
            continue;
        }
        if (!char.IsControl(key.KeyChar)) password.Append(key.KeyChar);
    }
    Console.WriteLine();
    return password.ToString();
}

record UpdateEventRequest(string Name, DateOnly Date, string? Location);
record CreateEventRequest(string Name, DateOnly Date, string? Location, bool FaceSearchEnabled);
record UpdateEventFaceSearchRequest(bool Enabled);
record UpdatePhotoRetentionRequest(bool AutomaticDeletionEnabled, int RetentionDays);
record CreatePositionRequest(string Name);
record CreatePhotographerInvitationRequest(string Email);
record AcceptPhotographerInvitationRequest(string Token, string Password);
record CreatePhotographerAssignmentRequest(Guid PhotographerId, Guid PositionId);
record DeleteEventPhotosRequest(Guid[]? PhotoIds = null, bool DeleteAll = false);
record CameraIngestionStartRequest(Guid EventId, Guid PositionId);
record LoginRequest(string Email, string Password);
