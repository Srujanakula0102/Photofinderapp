# End-to-end workflow test cases

Use a disposable database, isolated test storage and non-sensitive images. These are expected results, not executed tests. Record ID, date, environment, actual result, pass/fail and evidence. Destructive tests must use test events.

## Setup
Start PostgreSQL, API and UI using DEVELOPMENT.md. Bootstrap Admin, create two events, invite a Photographer and assign one position. Use separate browser sessions for roles. Prepare valid JPG/PNG, duplicate bytes, corrupt and large files, and a logo. Start AI for face tests.

| ID | Role | Action | Expected |
| --- | --- | --- | --- |
| A01 | Guest | Open organizer and look for registration | Login only, no public signup |
| A02 | Admin | Bootstrap, login, refresh, logout | Session persists then ends |
| A03 | Anonymous | Call admin endpoint or mutate without CSRF | Access denied or CSRF rejected |
| A04 | Admin | Create two events and positions | Separate links and photos |
| A05 | Admin | Create invitation | One-time acceptance; reuse rejected |
| P01 | Photographer | Accept invite and sign in | Only assigned targets visible |
| P02 | Photographer | Upload to another position or edit event | Server denies request |
| A06 | Admin | Assign and remove a position | Photographer access changes |
| A07 | Admin | Upload JPG and PNG | Photos persist and appear in event |
| A08 | Admin | Upload same file twice | Duplicate rejected |
| A09 | Admin | Upload corrupt or unsupported file | Useful error; no visible partial photo |
| A10 | Admin | Upload mixed valid and invalid files | Valid succeed; invalid identified |
| G01 | Guest | Open link and QR on reachable host | Correct event loads |
| G02 | Guest | Filter, favorite, view and navigate | Correct photos and controls |
| G03 | Guest | Download without watermark | Original downloaded |
| G04 | Guest | Keep gallery open during upload | New photo appears live |
| G05 | Guest | Open invalid token | Event unavailable |
| F01 | Admin | Create gallery-only event with AI stopped | Upload and gallery work |
| F02 | Admin | Enable face search and prepare photos | Progress shown |
| F03 | Guest | Search with consent and clear selfie | Ranked event-only matches or no-match message |
| F04 | Guest | Search without consent or with invalid/oversized image | Request rejected |
| F05 | Guest | Repeat searches rapidly | Rate limit applies |
| F06 | Operator | Stop AI during search/indexing | Gallery remains available; errors and retries visible |
| F07 | Admin | Disable then enable face search | Vectors removed then requeued |
| F08 | Guest | Search two events | No cross-event matches |
| W01 | Admin | Upload logo, choose size, corner, opacity | Settings persist |
| W02 | Guest | Download with watermark | Logo present; stored original unchanged |
| W03 | Admin | Replace logo and disable watermark | New downloads reflect settings |
| C01 | Admin | Save valid Cloudinary credentials | Verified, secret hidden |
| C02 | Admin | Save invalid credentials | Rejected; previous settings preserved |
| C03 | Admin | Upload after cloud setup | New original stored in cloud |
| C04 | Admin | Open old local photo | Still available |
| C05 | Admin | Delete cloud photo | Cloud object and face data removed |
| D01 | Admin | Delete selected photos | Only selected disappear |
| D02 | Admin | Delete all in event A | Event B unaffected |
| D03 | Operator | Simulate storage deletion failure | Hidden photo and retryable cleanup state |
| D04 | Admin | Retry after restoring storage | Cleanup resolves |
| R01 | Admin | Set 2, 3, 4, 7 or 14 days | Per-event setting persists |
| R02 | Admin | Enable retention for expired test event | Eligible photos deleted on cleanup |
| R03 | Operator | Disable retention | No expiry deletion |
| P03 | Photographer | Start uploader with assigned target | Monitoring shown |
| P04 | Photographer | Copy file gradually | Waits until stable |
| P05 | Photographer | Copy large photo | Upload copy compressed if possible; original retained |
| P06 | Photographer | Disconnect and reconnect | Retry without duplicate |
| P07 | Photographer | Copy invalid file | Failure explained; file moved to Failed |
| P08 | Photographer | Complete upload | Source in Processed; guest gallery updated |
| L01 | Admin | Start local watcher in Development | Selected event and folder shown |
| L02 | Admin | Copy valid and invalid files | Counts and failure status update |
| E01 | Admin | Delete test event with photos and logo | Assets removed or cleanup errors reported |
| S01 | Operator | Restart services | Data persists; pending work resumes |
| S02 | Operator | Restart production with persistent keys | Protected settings readable |
| S03 | Operator | Use non-local HTTP in uploader | HTTPS required |

## Evidence
Inspect browser Network responses, API logs, test storage and database records. Never share secrets or selfies. Real cloud tests may incur charges. Restore stopped services after failure tests.
