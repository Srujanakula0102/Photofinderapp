using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using SkiaSharp;

namespace PhotographerUploader;

internal sealed class UploaderForm : Form
{
    private readonly TextBox _server = new() { Text = "https://api.photosfinder.example.com", Width = 390 };
    private readonly TextBox _email = new() { Width = 220 };
    private readonly TextBox _password = new() { Width = 220, UseSystemPasswordChar = true };
    private readonly Button _signIn = new() { Text = "Sign in", AutoSize = true };
    private readonly ComboBox _assignment = new() { Width = 460, DropDownStyle = ComboBoxStyle.DropDownList, Enabled = false };
    private readonly TextBox _folder = new() { Width = 390, ReadOnly = true };
    private readonly Button _browse = new() { Text = "Choose folder…", AutoSize = true, Enabled = false };
    private readonly Button _monitor = new() { Text = "Start monitoring", AutoSize = true, Enabled = false };
    private readonly Label _connectionStatus = new() { AutoSize = true, Text = "Sign in with an Admin or Photographer account." };
    private readonly Label _monitorStatus = new() { AutoSize = true, Text = "Monitoring is stopped." };
    private readonly Label _queueStatus = new() { AutoSize = true, Text = "Uploaded 0 · Waiting 0 · Failed 0" };
    private readonly ListBox _activity = new() { Dock = DockStyle.Fill };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };
    private readonly ConcurrentDictionary<string, byte> _activeFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long Size, DateTime Modified, int StableTicks)> _observed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _retryAfter = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _retryAttempts = new(StringComparer.OrdinalIgnoreCase);
    private HttpClient? _http;
    private string? _folderPath;
    private bool _monitoring;
    private bool _scanBusy;
    private int _uploaded;
    private int _failed;

    public UploaderForm()
    {
        Text = "PhotosFinder Camera Uploader";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(700, 590);
        Size = new Size(760, 650);
        BuildLayout();
        _signIn.Click += async (_, _) => await SignInAsync();
        _browse.Click += (_, _) => ChooseFolder();
        _monitor.Click += (_, _) => ToggleMonitoring();
        _timer.Tick += async (_, _) => await ScanAsync();
        FormClosed += (_, _) => { _timer.Stop(); _http?.Dispose(); };
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 1, RowCount = 8 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);

        root.Controls.Add(new Label
        {
            Text = "PhotosFinder camera uploader",
            Font = new Font(Font.FontFamily, 16, FontStyle.Bold),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 12)
        });
        root.Controls.Add(Row("API address", _server));
        var signInRow = Row("Email", _email);
        signInRow.Controls.Add(new Label { Text = "Password", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(14, 8, 4, 4) });
        signInRow.Controls.Add(_password);
        signInRow.Controls.Add(_signIn);
        root.Controls.Add(signInRow);
        root.Controls.Add(_connectionStatus);
        root.Controls.Add(Row("Event / upload position", _assignment));
        var folderRow = Row("Transfer folder", _folder);
        folderRow.Controls.Add(_browse);
        root.Controls.Add(folderRow);

        var monitorPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = new Padding(0, 8, 0, 6) };
        monitorPanel.Controls.Add(_monitor);
        monitorPanel.Controls.Add(_monitorStatus);
        root.Controls.Add(monitorPanel);

        var lower = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        lower.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        lower.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        lower.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        lower.Controls.Add(new Label
        {
            Text = "Photos above 4.8 MB are compressed before upload to stay under 5 MB. The original camera file stays on this laptop in Processed after a successful upload.",
            AutoSize = true,
            MaximumSize = new Size(680, 0),
            ForeColor = Color.FromArgb(70, 70, 70),
            Margin = new Padding(0, 6, 0, 8)
        });
        lower.Controls.Add(_queueStatus);
        lower.Controls.Add(_activity);
        root.Controls.Add(lower);
    }

    private static FlowLayoutPanel Row(string title, Control control)
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = new Padding(0, 3, 0, 3) };
        panel.Controls.Add(new Label { Text = title, Width = 155, AutoSize = false, Anchor = AnchorStyles.Left, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 7, 3, 4) });
        panel.Controls.Add(control);
        return panel;
    }

    private async Task SignInAsync()
    {
        _signIn.Enabled = false;
        try
        {
            var baseUri = NormalizeBaseUri(_server.Text);
            var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), UseCookies = true };
            _http?.Dispose();
            _http = new HttpClient(handler) { BaseAddress = baseUri, Timeout = TimeSpan.FromMinutes(3) };
            var token = await GetCsrfTokenAsync();
            using var login = new HttpRequestMessage(HttpMethod.Post, "api/auth/login")
            {
                Content = JsonContent.Create(new { email = _email.Text.Trim(), password = _password.Text })
            };
            login.Headers.Add("X-CSRF-TOKEN", token);
            using var response = await _http.SendAsync(login);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(response.StatusCode == HttpStatusCode.Unauthorized
                    ? "Sign-in failed. Check the email and password, or ask the Admin to confirm your account."
                    : $"Sign-in failed ({(int)response.StatusCode}). Check the website address and try again.");

            var loginResult = await response.Content.ReadFromJsonAsync<LoginResponse>()
                ?? throw new InvalidOperationException("The server did not return account details.");
            var isAdmin = loginResult.Roles.Contains("Admin", StringComparer.OrdinalIgnoreCase);
            if (!isAdmin && !loginResult.Roles.Contains("Photographer", StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("This app is for Admin and Photographer accounts.");

            using var assignmentResponse = await _http.GetAsync("api/auth/upload-targets");
            if (!assignmentResponse.IsSuccessStatusCode) throw new InvalidOperationException("Could not load event upload positions.");
            var assignments = await assignmentResponse.Content.ReadFromJsonAsync<List<PhotographerAssignment>>() ?? [];
            if (assignments.Count == 0)
                throw new InvalidOperationException(isAdmin
                    ? "There are no active event positions yet. Create an event first in the Admin website."
                    : "Your account has no active assigned event positions. Ask the Admin to assign you to one.");

            _assignment.DataSource = assignments;
            _assignment.DisplayMember = nameof(PhotographerAssignment.DisplayName);
            _assignment.Enabled = true;
            _browse.Enabled = true;
            _monitor.Enabled = _folderPath is not null;
            _connectionStatus.Text = isAdmin
                ? $"Signed in as Admin ({_email.Text.Trim()}). You can upload to any active event position."
                : $"Signed in as Photographer ({_email.Text.Trim()}). You can upload to assigned positions only.";
            _password.Clear();
            AddActivity("Signed in and loaded assigned event positions.");
        }
        catch (Exception exception)
        {
            _connectionStatus.Text = exception.Message;
            AddActivity(exception.Message);
        }
        finally { _signIn.Enabled = true; }
    }

    private async Task<string> GetCsrfTokenAsync()
    {
        using var response = await _http!.GetAsync("api/auth/csrf");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("token").GetString() ?? throw new InvalidOperationException("The server did not return a security token.");
    }

    private static Uri NormalizeBaseUri(string text)
    {
        if (!Uri.TryCreate(text.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && !(uri.IsLoopback && uri.Scheme == Uri.UriSchemeHttp)))
            throw new InvalidOperationException("Enter the production API address using HTTPS. HTTP is allowed only for localhost development.");
        return uri;
    }

    private void ChooseFolder()
    {
        using var dialog = new FolderBrowserDialog { Description = "Choose the folder where camera software saves transferred photos." };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _folderPath = dialog.SelectedPath;
        _folder.Text = _folderPath;
        Directory.CreateDirectory(Path.Combine(_folderPath, "Processed"));
        Directory.CreateDirectory(Path.Combine(_folderPath, "Failed"));
        _monitor.Enabled = _http is not null;
    }

    private void ToggleMonitoring()
    {
        if (_monitoring)
        {
            _monitoring = false;
            _timer.Stop();
            _assignment.Enabled = true;
            _browse.Enabled = true;
            _monitor.Text = "Start monitoring";
            _monitorStatus.Text = "Monitoring is stopped. Photos still in the transfer folder will be checked when monitoring starts again.";
            return;
        }
        if (_http is null || _folderPath is null || _assignment.SelectedItem is not PhotographerAssignment)
        {
            _monitorStatus.Text = "Sign in, choose an assigned event position, and select the camera transfer folder first.";
            return;
        }
        _monitoring = true;
        _assignment.Enabled = false;
        _browse.Enabled = false;
        _monitor.Text = "Stop monitoring";
        _monitorStatus.Text = "Watching the selected folder. Keep this app open during the event.";
        AddActivity("Monitoring started.");
        _timer.Start();
    }

    private async Task ScanAsync()
    {
        if (!_monitoring || _scanBusy || _folderPath is null) return;
        if (_activeFiles.Count >= 4) return;
        _scanBusy = true;
        try
        {
            foreach (var path in Directory.EnumerateFiles(_folderPath, "*", SearchOption.TopDirectoryOnly))
            {
                var extension = Path.GetExtension(path).ToLowerInvariant();
                if (extension is not (".jpg" or ".jpeg" or ".png")) continue;
                var info = new FileInfo(path);
                var previous = _observed.GetValueOrDefault(path);
                var stableTicks = previous.Size == info.Length && previous.Modified == info.LastWriteTimeUtc ? previous.StableTicks + 1 : 1;
                _observed[path] = (info.Length, info.LastWriteTimeUtc, stableTicks);
                if (stableTicks < 2 || _activeFiles.ContainsKey(path) || _retryAfter.GetValueOrDefault(path) > DateTime.UtcNow) continue;
                if (!_activeFiles.TryAdd(path, 0)) continue;
                _observed.Remove(path);
                _ = UploadFileAsync(path);
                if (_activeFiles.Count >= 4) break;
            }
            RefreshQueueStatus();
        }
        catch (Exception exception) { _monitorStatus.Text = $"Could not scan the transfer folder: {exception.Message}"; }
        finally { _scanBusy = false; }
    }

    private async Task UploadFileAsync(string path)
    {
        try
        {
            byte[] originalBytes;
            await using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                if (source.Length is 0 or > 100 * 1024 * 1024) throw new InvalidDataException("File is empty or larger than the supported 100 MB camera-input limit.");
                using var memory = new MemoryStream();
                await source.CopyToAsync(memory);
                originalBytes = memory.ToArray();
            }
            var prepared = PrepareImage(originalBytes, Path.GetFileName(path));
            var assignment = (PhotographerAssignment)_assignment.SelectedItem!;
            using var multipart = new MultipartFormDataContent();
            var content = new ByteArrayContent(prepared.Bytes);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(prepared.ContentType);
            multipart.Add(content, "file", prepared.FileName);
            var token = await GetCsrfTokenAsync();
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"api/events/{assignment.EventId}/uploads?positionId={assignment.PositionId}") { Content = multipart };
            request.Headers.Add("X-CSRF-TOKEN", token);
            using var response = await _http!.SendAsync(request);
            var errorDetail = response.IsSuccessStatusCode ? "" : await ReadErrorAsync(response);
            if (response.IsSuccessStatusCode)
            {
                MoveSource(path, "Processed");
                _retryAfter.Remove(path);
                _retryAttempts.Remove(path);
                _uploaded++;
                AddActivity($"Uploaded {Path.GetFileName(path)} ({FormatSize(originalBytes.Length)} → {FormatSize(prepared.Bytes.Length)}). ");
                _monitorStatus.Text = "Upload complete. Watching for more photos.";
            }
            else if (response.StatusCode == HttpStatusCode.Conflict &&
                     errorDetail.Contains("already been uploaded", StringComparison.OrdinalIgnoreCase))
            {
                MoveSource(path, "Processed");
                _retryAfter.Remove(path);
                _retryAttempts.Remove(path);
                _uploaded++;
                AddActivity($"Already in this event; moved duplicate source to Processed: {Path.GetFileName(path)}");
            }
            else if ((int)response.StatusCode is >= 400 and < 500)
            {
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden || (int)response.StatusCode == 429)
                {
                    ScheduleRetry(path, response.StatusCode == HttpStatusCode.Unauthorized
                        ? "Your sign-in has expired. Sign in again; this photo remains in the transfer folder."
                        : response.StatusCode == HttpStatusCode.Forbidden
                            ? "Your event assignment changed or access expired. Contact the Admin; this photo remains queued."
                            : "The server is receiving uploads too quickly. This photo remains queued and will retry.");
                    if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        _monitoring = false;
                        _timer.Stop();
                        _monitor.Text = "Start monitoring";
                        _assignment.Enabled = true;
                        _browse.Enabled = true;
                    }
                    return;
                }
                MoveSource(path, "Failed");
                _failed++;
                AddActivity($"Could not upload {Path.GetFileName(path)}: {errorDetail}");
            }
            else
            {
                ScheduleRetry(path, $"Server temporarily unavailable ({(int)response.StatusCode}); keeping the source file and retrying.");
            }
        }
        catch (IOException)
        {
            _retryAfter[path] = DateTime.UtcNow.AddSeconds(3);
            AddActivity($"Still copying or file is busy: {Path.GetFileName(path)}. It will be checked again.");
        }
        catch (InvalidDataException exception)
        {
            try { MoveSource(path, "Failed"); } catch { }
            _failed++;
            AddActivity($"Could not process {Path.GetFileName(path)}: {exception.Message}");
        }
        catch (Exception exception)
        {
            ScheduleRetry(path, $"Upload could not reach the server: {exception.Message}. The source is kept and will retry.");
        }
        finally
        {
            _activeFiles.TryRemove(path, out _);
            if (IsHandleCreated) BeginInvoke(RefreshQueueStatus);
        }
    }

    private static (byte[] Bytes, string FileName, string ContentType) PrepareImage(byte[] source, string sourceFileName)
    {
        const int targetBytes = 4_800_000;
        var fileType = DetectImageType(source);
        using var bitmap = SKBitmap.Decode(source) ?? throw new InvalidDataException("This file is not a decodable JPG or PNG image.");
        if (bitmap.Width < 1 || bitmap.Height < 1 || (long)bitmap.Width * bitmap.Height > 100_000_000)
            throw new InvalidDataException("Image dimensions exceed the supported limit.");

        var pixels = (long)bitmap.Width * bitmap.Height;
        if (source.Length <= targetBytes && pixels <= 25_000_000)
            return (source, sourceFileName, fileType);

        var current = bitmap;
        SKBitmap? resized = null;
        try
        {
            if (pixels > 25_000_000)
            {
                var scale = Math.Sqrt(25_000_000d / pixels);
                var info = new SKImageInfo(Math.Max(1, (int)(bitmap.Width * scale)), Math.Max(1, (int)(bitmap.Height * scale)));
                resized = bitmap.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                    ?? throw new InvalidDataException("The photo could not be resized.");
                current = resized;
            }

            while (true)
            {
                for (var quality = 90; quality >= 55; quality -= 5)
                {
                    using var image = SKImage.FromBitmap(current);
                    using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, quality)
                        ?? throw new InvalidDataException("The photo could not be compressed.");
                    var bytes = encoded.ToArray();
                    if (bytes.Length <= targetBytes)
                    {
                        var compressedName = Path.GetFileNameWithoutExtension(sourceFileName) + ".jpg";
                        return (bytes, compressedName, "image/jpeg");
                    }
                }
                var newWidth = (int)Math.Floor(current.Width * 0.85);
                var newHeight = (int)Math.Floor(current.Height * 0.85);
                if (newWidth < 640 || newHeight < 640)
                    throw new InvalidDataException("This image could not be reduced below 5 MB without making it too small. Resize it in the camera software and retry.");
                var next = current.Resize(new SKImageInfo(newWidth, newHeight), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                    ?? throw new InvalidDataException("The photo could not be resized.");
                if (resized is not null && !ReferenceEquals(current, bitmap)) resized.Dispose();
                resized = next;
                current = resized;
            }
        }
        finally { resized?.Dispose(); }
    }

    private static string DetectImageType(byte[] bytes)
    {
        if (bytes.Length >= 8 && bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return "image/png";
        if (bytes.Length >= 3 && bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff) return "image/jpeg";
        throw new InvalidDataException("Only valid JPG and PNG camera photos are supported.");
    }

    private void ScheduleRetry(string path, string message)
    {
        var attempt = _retryAttempts.GetValueOrDefault(path);
        var delay = Math.Min(60, 5 * (1 << Math.Min(attempt, 4)));
        _retryAttempts[path] = attempt + 1;
        _retryAfter[path] = DateTime.UtcNow.AddSeconds(delay);
        _monitorStatus.Text = message;
        AddActivity(message);
    }

    private async Task<string> ReadErrorAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        try { return JsonDocument.Parse(body).RootElement.GetProperty("message").GetString() ?? $"Upload rejected ({(int)response.StatusCode})."; }
        catch { return $"Upload rejected ({(int)response.StatusCode})."; }
    }

    private void MoveSource(string path, string folder)
    {
        var destinationFolder = Path.Combine(_folderPath!, folder);
        Directory.CreateDirectory(destinationFolder);
        var destination = Path.Combine(destinationFolder, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}-{Path.GetFileName(path)}");
        File.Move(path, destination);
    }

    private void RefreshQueueStatus()
    {
        if (IsDisposed || _folderPath is null) return;
        int waiting;
        try { waiting = Directory.EnumerateFiles(_folderPath, "*", SearchOption.TopDirectoryOnly).Count(file => Path.GetExtension(file).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png"); }
        catch { waiting = 0; }
        _queueStatus.Text = $"Uploaded {_uploaded} · Waiting {waiting} · Failed {_failed}";
    }

    private void AddActivity(string text)
    {
        if (InvokeRequired) { BeginInvoke(() => AddActivity(text)); return; }
        _activity.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  {text}");
        while (_activity.Items.Count > 200) _activity.Items.RemoveAt(_activity.Items.Count - 1);
    }

    private static string FormatSize(long bytes) => bytes < 1024 * 1024 ? $"{bytes / 1024d:0} KB" : $"{bytes / (1024d * 1024):0.00} MB";

    private sealed class PhotographerAssignment
    {
        public Guid EventId { get; init; }
        public string Event { get; init; } = "";
        public Guid PositionId { get; init; }
        public string Position { get; init; } = "";
        public string DisplayName => $"{Event} · {Position}";
    }

    private sealed class LoginResponse
    {
        public string Email { get; init; } = "";
        public List<string> Roles { get; init; } = [];
    }
}
