# Project notes

Use this folder for architecture decisions, API contracts, deployment notes, and implementation plans that apply across the UI, backend, and AI service.

## Approved authentication decisions (11 October 2026)

- Email and password sign-in for the first release; other providers can be added later.
- Browser session uses an ASP.NET Core Identity HttpOnly cookie, with antiforgery tokens on state-changing requests.
- No public registration. The first Admin is created privately with the backend `bootstrap-admin` command; the command prompts for credentials and will not create another bootstrap Admin if one already exists.
- Admins can create one-time Photographer invitation links and assign Photographer accounts to event positions. Photographers can upload only to their assigned positions; Admins retain access to all positions. Event editing and position creation remain Admin-only. Authenticated uploads are enabled in all environments, and production cookies require HTTPS.

## Approved local face-search prototype (11 October 2026)

- Prototype uses OpenCV YuNet for face detection and OpenVINO CPU inference with ArcFace for 512-dimensional embeddings; model files are downloaded locally and not committed.
- The API stores indexed event-photo embeddings linked to each photo. Cascading photo deletion removes the embeddings.
- Guest search requires explicit consent. Query photos and query embeddings remain in memory and are not retained; search is limited to five requests per minute per IP.
- Face matches are best-effort and must not be presented as identity verification. Evaluate accuracy on representative, consented event photos before enabling production use.
- Local vector comparisons are in-memory and intended for a small prototype gallery. Production requires private service networking, privacy review, and a scalable vector index.

## Live gallery updates

- The public event page connects to a SignalR hub using the event's public token. The hub validates that the event is active and joins only that event's group.
- Successful photo uploads broadcast event-scoped photo metadata. The guest gallery updates without refreshing and reconnects/refetches the latest page after a dropped connection.
- Guest selfies and query embeddings are not kept for automatic re-matching. Guests with an active face-search filter are told when later photos arrive and can search again after the Admin prepares those photos for face search.

## Guest gallery sharing

- The Admin organizer panel displays the public gallery link and a downloadable QR code. QR generation runs in the browser; the link includes the event's public token so the gallery can load the correct event.
- A localhost guest link only works on the same computer. Sharing with phones or guests requires serving the app from a reachable LAN or public address.

## Photo deletion and retention

- Admins can delete up to 100 selected photos per action or select all event photos for a confirmed bulk deletion. Stored image variants and face embeddings are removed with the photo records.
- Automatic retention cleanup is off by default. Admins can enable daily cleanup and choose 20, 40, or 60 days. The backend deletes expired local files and photo records; it can process cleanup only while the API is running.

## Multiple events

- Admins can create and switch between active events. New events get a cryptographically random public token and a `General` position for initial uploads.
- Event photo records, local storage paths, positions, face embeddings, guest links, and retention settings are scoped by event ID. Public gallery and face-search requests resolve their event from that event's public token and only compare that event's indexed faces.
- Admin role access is global across events. The Windows camera uploader is in `photographer-uploader/`: it signs in with either role, gives Admins all active event positions and Photographers only assigned positions, watches a local camera transfer folder, retries network/server failures while leaving source files in place, compresses/resizes uploads to a 4.8 MB target, and moves successful source files into `Processed`. It requires HTTPS outside localhost.
- Production deployment, durable Data Protection keys, actual frontend CORS/domain settings, live Cloudinary verification, and local-photo migration are still required before real-event use.

## Cloudinary photo storage

- Admins configure and verify one Cloudinary account from Organizer → Photo controls.
- API secret is encrypted at rest with ASP.NET Core Data Protection; persist and protect the key ring across production restarts/deployments.
- New originals use Cloudinary after configuration. Existing local files stay local and remain readable; automatic migration from local storage is not implemented.
- Thumbnail and preview URLs are Cloudinary transformations. Deletion and retention remove the Cloudinary original. These flows still need a live account end-to-end check.
- Authenticated uploads are enabled in all environments. Production cookies are secure-only and upload requests are rate-limited; the deployed website's CORS origin still needs configuration.

## Deferred product ideas

Keep these for a later planning discussion; do not treat them as part of the current implementation milestone:

- Guest QR uploads for their own photos and videos
- Video playback
- Guestbook and voice messages
- Live slideshow
- Event branding
- Invitations and RSVPs
- Paid plans and billing
