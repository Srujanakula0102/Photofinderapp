# PhotosFinder development guide

## Product and architecture
PhotosFinder collects event photos, provides a guest gallery and optionally searches by face. Admins manage events and permissions. Photographers upload from a Windows laptop.

| Folder | Technology and responsibility |
| --- | --- |
| ui | React, TypeScript, Vite. Guest gallery, organizer login and admin dashboard |
| backend/api | ASP.NET Core 10, EF Core, PostgreSQL. API, permissions, storage, background work |
| ai/service | FastAPI, OpenCV YuNet and OpenVINO ArcFace. Private face embeddings |
| photographer-uploader | .NET Windows Forms and SkiaSharp. Folder monitoring and upload |
| infrastructure | Optional PostgreSQL Docker Compose |
| docs | Development and test guides |

## User flows
- Guest opens an event link or QR code, filters photos by position, favorites and downloads. Optional face search requires consent. Gallery-only events work without AI.
- Admin privately bootstraps the first account, signs in, creates events and positions, chooses the search mode, invites photographers and assigns positions. Admin can upload, delete selected or all photos, configure retention, Cloudinary and download watermarks.
- Photographer accepts a one-time invitation, signs in and sees assigned upload targets. Camera software writes to a laptop folder. The uploader waits for files to stabilize and sends them to the authorized target.
- Operator hosts the web app, API, database and optional private AI service.

## Data flow and implementation
The API validates permissions and image contents, checks event-level SHA-256 duplicates, creates thumbnails and previews using PhotoImageProcessor, and stores originals locally or in Cloudinary through PhotoStorageRouter. PostgreSQL holds metadata, accounts, assignments, settings and face vectors. SignalR notifies open galleries of new photos.

Program.cs defines routes and security. Data/PhotosFinderDbContext.cs and Data/Migrations contain schema and migrations. Services/PhotoFaceIndexingService.cs queues AI work with retries. FaceAiClient.cs calls the private service. Only event embeddings are saved; guest queries are transient. Matching is best effort and event scoped. The prototype compares vectors in memory.

CloudinarySettingsStore encrypts the cloud API secret with ASP.NET Data Protection. Existing local photos do not move automatically. Cloudinary transformations serve variants. Download watermark settings include logo, size, corner and opacity. Originals remain unchanged.

PhotoRetentionCleanupService checks at startup and hourly. Current API allows 2, 3, 4, 7 or 14 days after the event, with deletion eligible the following UTC date. Deletion removes face data and hides pending photos before storage cleanup. Failed cleanup can be retried. CameraIngestionService is a development-only API-host watcher. Production laptops use the desktop uploader. It compresses oversized upload copies toward 4.8 MB, keeps originals in Processed on success, moves invalid files to Failed and retries temporary failures. Large PNG conversion can lose transparency.

## Security
ASP.NET Identity uses HttpOnly cookies, Secure in production, SameSite Lax and X-CSRF-TOKEN for mutations. Public signup is disabled. Admin routes require the Admin role. Photographer uploads require assigned positions. Rate limits protect upload and face-search routes. Never publish real credentials, private photos, database dumps, model files or key rings.

## Local setup
Install .NET 10, Node.js/npm, PostgreSQL and Python for optional AI. Create database photosfinder. Copy backend/api/appsettings.Development.example.json to appsettings.Development.json and enter your local connection string. Keep the actual file private.

From the repository root, bootstrap the first admin once:
```powershell
dotnet run --project backend/api/server.csproj --launch-profile http -- bootstrap-admin
```
Start API in its own terminal:
```powershell
dotnet run --project backend/api/server.csproj --launch-profile http
```
In a second terminal from root:
```powershell
Set-Location ui
npm ci
npm run dev
```
Open http://localhost:5173. API health is http://localhost:5180/api/health and checks the process only. See ai/README.md for model setup and matching private AI key. Start AI only for face search.

## Desktop app
```powershell
dotnet publish photographer-uploader/PhotographerUploader.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```
Copy PhotosFinder Camera Uploader.exe from photographer-uploader/bin/Release/net10.0-windows/win-x64/publish/ to the Windows laptop. Enter the HTTPS API address, sign in, choose an authorized position and camera folder, then start monitoring. Localhost HTTP is for development. The app is portable and unsigned.

## API map
| Area | Routes |
| --- | --- |
| Session | GET /api/auth/csrf, POST /api/auth/login, GET /api/auth/me, POST /api/auth/logout |
| Events | GET/POST /api/admin/events, DELETE /api/admin/events/{eventId}, PUT /api/events/{eventId} |
| Positions | POST /api/events/{eventId}/positions |
| Invitations | POST /api/admin/photographer-invitations, POST /api/auth/accept-invitation |
| Assignments | GET/POST /api/admin/events/{eventId}/photographer-assignments, DELETE /api/admin/photographer-assignments/{assignmentId}, GET /api/auth/upload-targets |
| Gallery | GET /api/public/e/{token}, GET /api/public/e/{token}/photos, GET /api/public/e/{token}/photos/{photoId}/original |
| Search | POST /api/public/e/{token}/face-search, POST /api/admin/events/{eventId}/face-index, GET /api/admin/events/{eventId}/face-index/status |
| Upload | POST /api/events/{eventId}/uploads?positionId={id}, GET /api/admin/events/{eventId}/upload-status |
| Controls | GET/PUT /api/admin/events/{eventId}/watermark, PUT /api/admin/events/{eventId}/face-search, GET/PUT /api/admin/events/{eventId}/retention |
| Storage | GET/PUT /api/admin/storage/cloudinary, POST /api/admin/events/{eventId}/photos/delete, GET /api/admin/events/{eventId}/storage-cleanup-issues, POST /api/admin/storage-cleanup-issues/{issueId}/retry |
| Local watcher | GET /api/admin/camera-ingestion, POST /api/admin/camera-ingestion/start, POST /api/admin/camera-ingestion/stop |

Read Program.cs for request shapes. Production requires HTTPS, exact frontend origins, PostgreSQL, persistent protected Data Protection keys, Cloudinary credentials and private AI hosting. Set VITE_API_BASE_URL at UI build time. Linux needs matching SkiaSharp native runtime support. Verify real cloud upload/deletion and privacy obligations before live use. See GITHUB_SETUP.md for source control.

## GitHub publishing from Windows

Use PowerShell. First create a private empty repository named PhotosFinder on GitHub. Leave README, license and .gitignore unchecked. Copy its HTTPS URL. Do not put credentials in the URL.

```powershell
Set-Location "D:\photofinder\PhotosFinder"
git --version
git init -b main
git status --short
git add .
git diff --cached --stat
git status --short
```

Before committing, inspect the staged file list. Do not stage appsettings.Development.json, .env files, cloud credentials, photos, database dumps, AI models, key rings, or build/dependency folders. Review tracked file contents for secrets too. Remove any accidental staged file using git restore --staged <path> and add an ignore rule. If a secret was ever pushed, rotate it immediately.

Set your own name and email if Git asks:
```powershell
git config user.name "YOUR NAME"
git config user.email "YOUR GITHUB EMAIL"
git commit -m "Add PhotosFinder application and handover guides"
git remote add origin https://github.com/YOUR-USERNAME/PhotosFinder.git
git push -u origin main
```

Replace the example URL with the empty repository URL. Sign in through the browser if Git requests it. If origin already exists, inspect git remote -v before changing anything. If the remote already contains commits, stop and review its history before pushing. Do not force push.

Open the repository on GitHub and verify docs/DEVELOPMENT.md and docs/TEST_CASES.md, source folders and .gitignore are present. Private settings and photos should be absent. Cloning the repository does not provision PostgreSQL, secrets, AI models or cloud storage. Follow DEVELOPMENT.md to set them up.

