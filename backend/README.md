# Backend

The API project is in [`api/`](api/). It uses ASP.NET Core 10, EF Core, Npgsql, and PostgreSQL. Start it from the repository root with:

```powershell
dotnet run --project backend/api/server.csproj --launch-profile http
```

On startup, EF Core applies pending migrations. The current migration baselines an existing development schema, preserving its event and photo rows. Development also seeds a `demo` event when the database has none and backfills preview images for older uploaded photos. Local originals and generated variants are written beneath `backend/api/uploads/`. Authenticated event uploads are enabled in all environments; production must be configured with Cloudinary and the production frontend origin before real events.

The API uses ASP.NET Core Identity with Admin and Photographer roles. Browser sessions use an HttpOnly cookie, with antiforgery tokens required on state-changing requests. Public account registration is disabled. To create the first Admin, run `dotnet run --project backend/api/server.csproj --launch-profile http -- bootstrap-admin` from the repository root; the command prompts for credentials and refuses to bootstrap another Admin once one exists. Admins can create one-time Photographer invitation links in Organizer; links expire after 24 hours and are stored as hashes. Admins can assign Photographers to event positions. Uploads allow Admins anywhere and Photographers only to their assigned event positions. Event edits and position creation remain Admin-only. Production cookies require HTTPS, and uploads are rate-limited.

Each event has a `FaceSearchEnabled` setting. Admins choose Gallery only or Gallery + face search during event creation and can change it later from Organizer → Event management. Gallery-only events never enqueue AI indexing, and the public face-search endpoint refuses searches for them. Disabling face search removes stored face vectors for that event; enabling it queues existing photos again. The migration defaults existing events to enabled to preserve their current behavior.

Cloudinary can be configured in **Organizer → Photo controls → Cloudinary photo storage**. The API verifies the account before saving credentials, encrypts the API secret using ASP.NET Core Data Protection, and sends new originals to Cloudinary. Existing local photos are not moved automatically and continue to load from local disk. Cloudinary originals are deleted by individual deletion and retention cleanup; standard previews are served as Cloudinary transformations. Keep the Data Protection key ring persistent and protected when deploying, or the saved API secret cannot be decrypted after a restart or host change. Moving existing local photos to Cloudinary is not yet supported.

The production camera uploader is in [`../photographer-uploader/`](../photographer-uploader/). It supports both roles: Admins see all active event positions; Photographers see only assigned positions. It watches a local transfer folder, retries network/server failures while keeping source images in place, and moves uploaded files to `Processed`. Before upload it keeps photos at or below 4.8 MB when possible; larger files are JPEG-encoded and resized as needed. This changes the Cloudinary-stored file and can reduce image quality. The uploader keeps the camera source locally, requires HTTPS for non-localhost servers, and does not store passwords between app sessions. Configure the production frontend with `ui/.env.production` and set `Frontend:AllowedOrigins` and `Frontend:BaseUrl` on the API using the example settings.

Image processing uses SkiaSharp. Before Linux deployment, add its Linux native runtime package to `server.csproj`.
