# PhotosFinder

PhotosFinder is an event photography platform for collecting photos, sharing private event galleries and optionally finding photos by face. Admins manage events and photographer access. Guests browse through an event link or QR code. The Windows camera uploader watches a photographer's transfer folder.

## Project status

The source includes the web application, API, database migrations, private face-processing prototype, Cloudinary integration and Windows uploader. Production infrastructure has not been selected or verified here. A real deployment needs the configuration and checks below. Face search is best effort and does not establish identity.

## Architecture

| Component | Technology | Location |
| --- | --- | --- |
| Website | React 18, TypeScript, Vite, SignalR client | ui/ |
| API | ASP.NET Core 10, Identity, EF Core, SignalR, SkiaSharp | backend/api/ |
| Database | PostgreSQL via Npgsql | backend/api/Data/ |
| Face service | Python, FastAPI, OpenCV YuNet, OpenVINO ArcFace | ai/service/ |
| Camera uploader | .NET 10 Windows Forms, SkiaSharp | photographer-uploader/ |
| Local infrastructure | Optional Docker Compose PostgreSQL | infrastructure/ |
| Handover | Implementation guide and manual test cases | docs/ |

The browser calls the API. The API owns authorization, metadata, storage access and background work. PostgreSQL stores accounts, events, positions, photo metadata, assignments, settings and event face vectors. Images live in local storage or Cloudinary. The private AI service receives images from the API and returns embeddings. SignalR sends event-scoped gallery updates.

## User workflows

### Admin
1. Bootstrap the first account privately using the command below, then sign in through Organizer.
2. Create an event and choose Gallery only or Gallery + face search. Each event has its own public link, positions and settings.
3. Add positions, invite photographers using one-time links and assign positions.
4. Upload photos directly or use the Windows uploader. Check upload and face-index progress in the dashboard.
5. Share the gallery link or QR code. Configure a watermark logo, size, corner and opacity for guest downloads.
6. Select individual photos or all photos for deletion. Configure automatic retention and inspect retryable storage cleanup issues.
7. Configure Cloudinary in Photo controls. Credentials are checked before saving. The API secret is encrypted with ASP.NET Data Protection.

### Photographer
1. Accept the one-time invitation and create a password.
2. Open the Windows uploader, enter the API address and sign in.
3. Choose an assigned event position and the folder where camera transfer software saves files.
4. Start monitoring. Successful source files move to Processed; invalid files move to Failed. Temporary network errors are retried.
5. Check the queue before closing the app. Keep the laptop and network running during uploads.

Admins can also use the uploader for active event positions. Camera tether software must be configured separately. The API-host folder watcher is a local Development tool.

### Guest
1. Open the event link or scan its QR code on a reachable website.
2. Browse, filter by position, favorite and download photos.
3. For an AI-enabled event, consent to face search and provide a query image. Results are ranked within that event. Gallery-only events continue working when AI is down.

## Upload and storage flow

The uploader waits for files to stabilize and compresses oversized upload copies toward 4.8 MB when possible. Originals remain on the laptop after success. Large PNG conversion can lose transparency. The API checks access, image validity and event-level SHA-256 duplicates, generates variants and records metadata. Local thumbnails are 480px and previews up to 1800px. Cloudinary serves transformations for cloud-backed images.

Cloud configuration routes new uploads to Cloudinary. Existing local photos are not migrated automatically. Downloads can be watermarked while stored originals remain unchanged. Deleting a photo removes its face vectors and associated assets. Failed storage cleanup can be retried.

Automatic retention is checked at startup and hourly. The current API accepts 2, 3, 4, 7 or 14 days after the event date. Photos become eligible on the following UTC date after the retention period. Review the event date before enabling deletion.

## Face search

PhotoFaceIndexingService queues event photos for the private FastAPI service. The service detects faces and returns normalized 512-value embeddings. Event embeddings are stored in PostgreSQL. Guest query images and embeddings are transient. Search compares event vectors in memory, which limits scalability. Use a vector index and measure latency before large deployments. Lighting, angle and image quality affect matching.

AI requests require a shared private key. Search requires consent, limits query images to 5 MB and is rate-limited. Keep the AI service private. Review biometric consent, retention and deletion requirements before production.

## Security

ASP.NET Identity uses an HttpOnly cookie, Secure in production and SameSite Lax. Mutating requests require the X-CSRF-TOKEN header and associated cookie. Admin endpoints require the Admin role. Photographer uploads are restricted to assigned positions. Public registration is disabled. Passwords require at least 12 characters with uppercase, lowercase, number and symbol. Upload and face-search routes are rate-limited.

Never commit real passwords, Cloudinary secrets, AI keys, private photos, database dumps or Data Protection keys. Persist and protect the Data Protection key ring in production so cookies and encrypted settings survive restarts.

## Local setup

Install .NET 10 SDK, Node.js with npm, PostgreSQL and optionally Python 3.14 for the AI prototype. Create a PostgreSQL database named photosfinder. Copy backend/api/appsettings.Development.example.json to backend/api/appsettings.Development.json and fill in your local connection string. This private file is ignored by Git.

Run from the repository root in PowerShell. Bootstrap the first Admin once and enter credentials when prompted.

```powershell
dotnet run --project backend/api/server.csproj --launch-profile http -- bootstrap-admin
```

Start the API and leave the terminal open.

```powershell
dotnet run --project backend/api/server.csproj --launch-profile http
```

In another terminal from the root:

```powershell
Set-Location ui
npm ci
npm run dev
```

Open http://localhost:5173. Check http://localhost:5180/api/health for API process health. Sign in and load an event to verify database access. The API applies database migrations at startup.

For optional AI setup, follow [ai/README.md](ai/README.md). Match AI_API_KEY to the private Ai:ApiKey setting. Without AI, gallery-only events still work.

## Build the Windows uploader

From the repository root on Windows:

```powershell
dotnet publish photographer-uploader/PhotographerUploader.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

The executable is under photographer-uploader/bin/Release/net10.0-windows/win-x64/publish/. Distribute it through a trusted channel. This portable build is unsigned and does not update itself. Non-local API addresses must use HTTPS. See [uploader setup](photographer-uploader/README.md).

## Technical reference

- [Development guide](docs/DEVELOPMENT.md) covers API routes, data flow and implementation locations.
- [Workflow test cases](docs/TEST_CASES.md) cover roles, failures, storage, search and deletion. These are expected results until executed.
- backend/api/Program.cs defines routes, authorization, CSRF and startup.
- backend/api/Data/Migrations/ contains schema history.
- backend/api/Services/ contains indexing, retention, cloud settings, ingestion and cleanup.
- backend/api/Storage/ handles local/cloud storage and image processing.
- ui/src/App.tsx contains application flows. photographer-uploader/UploaderForm.cs contains desktop monitoring and retry logic.

Build checks from the root:

```powershell
dotnet build backend/api/server.csproj
dotnet build photographer-uploader/PhotographerUploader.csproj
Set-Location ui
npm run build
```

## Production deployment plan

1. Choose hosting for the website, API, PostgreSQL and optional private AI service. Keep database and AI endpoints private where possible.
2. Configure public HTTPS domains. Set Frontend:BaseUrl and Frontend:AllowedOrigins to the exact website origin. Build the UI with VITE_API_BASE_URL set to the public API address. Prefer same-site domains for cookie compatibility.
3. Set ConnectionStrings:PhotosFinder through the host's secret store. Apply and verify migrations against a backed-up database. Configure backups and restore testing.
4. Persist a protected ASP.NET Data Protection key ring across restarts and replicas. Configure Cloudinary in Admin using a dedicated account. Plan durable local storage if cloud is not configured.
5. Install the matching SkiaSharp native runtime for Linux deployments. Configure AI:BaseUrl and AI:ApiKey privately and set AI_API_KEY on the AI service. Measure CPU, memory, indexing time and search latency.
6. Bootstrap the first Admin privately. Invite photographers and publish the Windows uploader. Set up monitoring, logs with sensitive-data redaction, alerts and cleanup retries.
7. Run end-to-end tests with real authorized cloud credentials and test photos. Verify uploads, duplicate handling, permissions, gallery updates, watermark downloads, retention and deletion. Review privacy policies and expected storage, transfer and AI costs.

Production hosting, domains, cloud account, traffic targets, backup policy and AI capacity still need decisions. No production deployment or live cloud test is implied by this README.

## Source control

Keep local settings, environment files, media, build outputs, models and key rings out of Git. Use example configuration files for shared templates. Before pushing, inspect git status and git diff --cached. Never force push over shared work without reviewing it.

Repository workflow and environment-specific setup are also described in the development guide.
