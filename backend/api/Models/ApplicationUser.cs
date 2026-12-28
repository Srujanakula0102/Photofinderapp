using Microsoft.AspNetCore.Identity;

namespace PhotosFinder.Api.Models;

public sealed class ApplicationUser : IdentityUser<Guid>
{
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
