# PhotosFinder Camera Uploader

This Windows desktop app watches the folder used by camera tether/transfer software and sends complete JPG/PNG images to the PhotosFinder API. A Photographer signs in with the account created from the Admin invitation flow. The app lists only that account's assigned event positions.

## Build a standalone Windows app

From the repository root, run:

```powershell
dotnet publish photographer-uploader/PhotographerUploader.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

The standalone app is created at:

```text
photographer-uploader/bin/Release/net10.0-windows/win-x64/publish/PhotosFinder Camera Uploader.exe
```

Copy the executable to an Admin's or Photographer's Windows laptop. This first version is a portable executable, not an MSI installer and it does not update itself. Windows may show its normal warning for an unsigned app until the app is code-signed.

## Photographer setup

1. Camera software transfers photos to a folder on the laptop.
2. Open the uploader and enter the production API address (for example, `https://api.your-domain.com`). It must use HTTPS outside localhost.
3. Sign in. Admins can choose any active event and position; Photographers can choose only assigned event positions. Select the transfer folder.
4. Start monitoring. Keep the app, laptop, and internet connection available during the event.
5. Confirm the Uploaded/Waiting/Failed counts before leaving. Successful source files are moved into `Processed`; invalid files are moved into `Failed`; temporary server/network errors leave the original queued for retry.

## Image size handling

The upload copy is kept at or below 4.8 MB (decimal bytes) when it can be done without reducing either dimension below 640 pixels. Smaller supported JPG/PNG files are sent unchanged unless their dimensions exceed 25 megapixels. An oversized PNG is encoded as JPEG, so transparency is lost for that uploaded copy. Large photos may be resized and JPEG quality is reduced only as needed. The original camera file stays on the laptop under `Processed` after success; Cloudinary receives the compressed upload copy.

## Production configuration still needed

- Deploy the API and website with public HTTPS addresses, ideally on the same site (for example, `your-domain.com` and `api.your-domain.com`) so browser sign-in cookies work correctly.
- Configure `Frontend:BaseUrl` to the website URL and `Frontend:AllowedOrigins` to the exact browser origin. `backend/api/appsettings.Production.example.json` shows the shape; use environment variables or the host's secret/configuration store for real values.
- Set `VITE_API_BASE_URL` in `ui/.env.production` to the API URL before building the website. `ui/.env.production.example` is a template.
- Configure production PostgreSQL, Cloudinary, and persistent protected ASP.NET Data Protection keys.
- Create/verify the Admin account, invite each Photographer, and assign event positions before asking them to sign in.
- Verify a test upload, guest gallery display, face indexing if enabled, duplicate handling, reconnect/retry, and deletion against the deployed service before a live event.

The application does not store the Photographer password between sessions. Authentication uses the same secure Identity cookie and antiforgery token flow as the website; Cloudinary credentials are never given to the laptop app.
