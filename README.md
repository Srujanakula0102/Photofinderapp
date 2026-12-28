# Event Photo Finder

This repository is organized by application component. Start from the folder that matches the work you want to do:

| Folder | What lives there | When you work there |
| --- | --- | --- |
| [`ui/`](ui/) | React + TypeScript guest gallery and organizer screen | UI, layout, gallery interactions |
| [`backend/api/`](backend/api/) | ASP.NET Core API, PostgreSQL entities, and local image storage | Events, positions, photo uploads, API changes |
| [`ai/`](ai/) | Local FastAPI face detector and embedding service | Face search prototype and local model setup |
| [`infrastructure/`](infrastructure/) | Local PostgreSQL/pgvector Docker Compose setup | Local database and later deployment configuration |
| [`docs/`](docs/) | Architecture notes and implementation decisions | Project-wide design and roadmap |

## What to do on your computer

You said PostgreSQL is installed locally. Start its PostgreSQL service, then create a database named `photosfinder` (for example, in pgAdmin). The local connection string belongs in `backend/api/appsettings.Development.json`; that file is ignored by Git. A safe template is in `backend/api/appsettings.Development.example.json`. Keep the password out of the shared `appsettings.json`.

```powershell
dotnet run --project backend/api/server.csproj --launch-profile http
```

Create the first Admin once, in another terminal:

```powershell
dotnet run --project backend/api/server.csproj --launch-profile http -- bootstrap-admin
```

Enter the Admin email and password when prompted. The password is hidden while typing and is stored as a hash in PostgreSQL. Use a password with at least 12 characters, uppercase and lowercase letters, a number, and a symbol. The command refuses to create a bootstrap Admin if one already exists. Then open Organizer in the browser and sign in. There is no public registration or password-reset flow yet.

In a second PowerShell terminal, start the website:

```powershell
Set-Location ui
npm install
npm run dev
```

Open the local address Vite prints (usually `http://localhost:5173`). The development API seeds an example event using public token `demo` the first time it connects to the database.

### Camera-folder uploads

The Admin dashboard includes **Automatic camera-folder upload**. Set `CameraIngestion:FolderPath` in `backend/api/appsettings.Development.json` to the folder where your camera software saves transferred photos. If omitted, the API creates `backend/api/camera-inbox`. For example:

```json
"CameraIngestion": {
  "FolderPath": "C:\\PhotosFinder\\CameraInbox"
}
```

Start the backend and UI, sign in as Admin, select the event and the **Upload to position**, then choose **Start monitoring**. Configure the camera transfer software to copy JPG/PNG files into that folder. The backend waits for each file copy to finish, validates it, checks for event duplicates, generates gallery previews, stores it with the selected event and position, and immediately notifies connected guest galleries. Successful files move into `Processed`; files that cannot be ingested move into `Failed` and the Admin panel explains the latest failure. Face-search data is prepared automatically in the background when the local AI service is running. Temporary AI connection errors are retried up to three times with increasing delays. The Admin **Uploads & Search** panel shows indexing progress and failures; **Retry or prepare photos** queues older or failed photos.

The built-in Admin camera-folder watcher is a Development-only local tool. For production, use the Windows camera uploader in [`photographer-uploader/`](photographer-uploader/): Admins can choose any active event position, while Photographers see only assigned positions. It watches the camera transfer folder, compresses uploads over 4.8 MB before sending, retries temporary server/network failures, and moves successful source files into `Processed`. The camera source remains on that laptop. Keep camera tether software configured to write JPG/PNG images into the selected folder.

Publish the Windows uploader for a photographer laptop with:

```powershell
dotnet publish photographer-uploader/PhotographerUploader.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

This creates the self-contained **PhotosFinder Camera Uploader.exe** under `photographer-uploader/bin/Release/net10.0-windows/win-x64/publish/`. Admins can select any active event position; Photographers can select only assigned positions. The production API address must use HTTPS; the uploader permits HTTP only for localhost development. Production hosting still needs its actual domain, PostgreSQL, persistent Data Protection keys, Cloudinary credentials, and frontend CORS origin configured.

If you prefer a separate disposable database instead of your PostgreSQL install, the optional Compose setup is in `infrastructure/`. From the project root run `docker compose -f infrastructure/docker-compose.yml up -d postgres`, then set the connection string to database `photosfinder`, user `photosfinder`, and the local-only password configured in that Compose file.

## Current implementation status

- The UI can load event and photo data from the API and supports position filters, favorites, full-screen viewing, and downloads.
- Admins can create events and switch between their galleries. Each event gets a random public token, a default `General` position, and separate photos, guest links, face-search records, and retention settings.
- The organizer can create events, switch between their galleries, edit event details, add positions, and upload JPG/JPEG/PNG originals.
- The API stores event, position, and photo metadata in PostgreSQL, detects event-level duplicates by SHA-256, and saves originals plus generated thumbnail/preview images through a local storage adapter.
- Gallery cards use 480px JPEG thumbnails; the viewer uses up-to-1800px JPEG previews. Original files remain available for download.
- EF Core migrations are enabled. The first migration safely baselines the existing development schema so current PostgreSQL data is preserved.
- ASP.NET Core Identity stores Admin and Photographer roles. Organizer sign-in uses an HttpOnly cookie and antiforgery tokens; production cookies require HTTPS.
- Public sign-up is disabled. The first Admin is created with the private `bootstrap-admin` command. Admins can create one-time Photographer invitation links and assign accounts to event positions. Photographers can upload only to their assigned positions; event edits and position creation remain Admin-only.
- Event edits and position creation require Admin access. Authenticated photo uploads are enabled in production; Admins can upload anywhere and Photographers only to assigned event positions. Upload requests are rate-limited.
- Local face search uses a private FastAPI/OpenVINO CPU service. Start it using [`ai/README.md`](ai/README.md). Uploaded photos remain available in guest galleries while face-search data is generated in the background. Deleting a photo cascades to its face-search data.
- Each event chooses **Gallery only** or **Gallery + face search** when created. Gallery-only uploads and displays photos without calling AI. Admins can change this in Organizer → Event management; turning face search off deletes that event's saved face vectors while keeping its photos, and turning it back on queues existing photos for preparation. The database migration preserves face search for events that already existed.
- Admins can upload or replace an event watermark logo and configure its size, position, and opacity. The watermark is applied to guest downloads; stored originals remain unchanged.
- The guest gallery subscribes to event-scoped SignalR updates and adds newly uploaded photos without a page refresh. If a guest already has a face-search filter active, the page explains that new uploads may need Admin indexing and asks the guest to search again; guest selfies and query embeddings are not retained for automatic live re-matching.
- Admins can copy the guest gallery link or generate and download a QR code. The QR code is generated locally in the browser; a localhost link is only reachable from that computer, so guest sharing requires hosting the app on a network or public address.
- Admins can delete selected photos or select and delete every photo in an event. Deletion first hides the photo and removes its face-search data; if file cleanup fails, Admin sees a retryable deletion status and can retry. Uploads clean up partially saved image files when a storage step fails. Admins can also enable daily automatic deletion with a 20, 40, or 60-day retention period; automatic deletion is off by default.
- The built-in API-host camera-folder watcher remains Development-only. Production camera ingestion uses the separately published photographer laptop uploader.
- Admins can configure Cloudinary in Photo controls. The API verifies credentials before saving them, encrypts the API secret at rest, and routes new photo originals to Cloudinary. Existing local photos remain on local storage; migration is not implemented.
- Cloudinary-backed thumbnails and previews use Cloudinary transformations. Admin deletion and automatic retention cleanup remove the Cloudinary original; metadata and face-search embeddings remain in PostgreSQL until the photo is deleted.
- Cloudinary integration is available in the app. Production deployment, durable Data Protection keys, local-photo migration, and end-to-end verification with the owner's Cloudinary account remain before real-event use.
- Local face search is a prototype; production face-search capacity and hosting remain to be implemented.

The image processor currently has the Windows native runtime for local development. Add the matching SkiaSharp native runtime package before deploying the API to Linux.
