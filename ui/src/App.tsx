import { useEffect, useMemo, useRef, useState } from "react";
import type { ChangeEvent, FormEvent } from "react";
import {
  ArrowDownToLine,
  ArrowLeft,
  ArrowRight,
  Camera,
  Check,
  ChevronDown,
  CloudUpload,
  Copy,
  Download,
  Heart,
  ImagePlus,
  Menu,
  Search,
  SlidersHorizontal,
  Sparkles,
  X,
} from "lucide-react";
import { HubConnectionBuilder, LogLevel } from "@microsoft/signalr";
import { toDataURL } from "qrcode";

type Photo = {
  id: string;
  src: string;
  fullSrc?: string;
  downloadSrc?: string;
  position: string;
  time: string;
  favorite: boolean;
  name: string;
  local?: boolean;
};
type EventPosition = { id: string; name: string };
type PhotographerAccount = { id: string; email: string };
type PhotographerAssignment = {
  id: string;
  photographerId: string;
  email: string;
  positionId: string;
  position: string;
};
type MyPhotographerAssignment = {
  eventId: string;
  event: string;
  positionId: string;
  position: string;
};
type ApiEvent = {
  id: string;
  name: string;
  date: string;
  location?: string;
  publicToken: string;
  faceSearchEnabled: boolean;
  watermarkEnabled: boolean;
  logoUrl?: string | null;
  watermarkSize: string;
  watermarkPosition: string;
  watermarkOpacity: number;
  positions: EventPosition[];
};
type ManagedEvent = {
  id: string;
  name: string;
  date: string;
  location?: string;
  publicToken: string;
  faceSearchEnabled: boolean;
  watermarkEnabled?: boolean;
  photoCount?: number;
};
type EventWatermarkSettings = {
  watermarkEnabled: boolean;
  logoUrl?: string | null;
  watermarkSize: string;
  watermarkPosition: string;
  watermarkOpacity: number;
};
type ApiPhoto = {
  id: string;
  fileName: string;
  position: string;
  uploadedAt: string;
  url: string;
  thumbnailUrl?: string;
  previewUrl?: string;
};
type AdminPhoto = {
  id: string;
  fileName: string;
  position: string;
  status:
    | "Pending"
    | "Uploaded"
    | "Processing"
    | "Indexed"
    | "Failed"
    | "FaceIndexFailed"
    | "DeletionPending";
  uploadedAt: string;
  thumbnailUrl: string;
};
type UploadStatus = {
  total: number;
  pending: number;
  uploaded: number;
  processing: number;
  indexed: number;
  failed: number;
  faceIndexFailed: number;
  deletionPending: number;
  readyForGuests: number;
};
type StorageCleanupIssue = {
  id: string;
  photoId: string;
  fileName: string;
  storageKey: string;
  error: string;
  createdAt: string;
};
type CloudinarySettingsStatus = {
  configured: boolean;
  cloudName?: string;
  apiKeyHint?: string;
  updatedAt?: string;
};
type FaceIndexStatus = {
  totalPhotos: number;
  photosWithFaces: number;
  facesFound: number;
  running: boolean;
  processedPhotos: number;
  failedPhotos: number;
  lastError?: string;
};
type CameraIngestionStatus = {
  folderPath: string;
  enabled: boolean;
  eventId?: string;
  positionId?: string;
  eventName?: string;
  positionName?: string;
  uploaded: number;
  failed: number;
  lastFile?: string;
  lastError?: string;
};

function diagnoseError(message: string) {
  const text = message.toLowerCase();
  if (/agree to the privacy|privacy notice/.test(text))
    return {
      cause: "The required face-search consent was not given.",
      fix: "Check the consent box below the face-search instructions, then choose your photo again.",
    };
  if (/need setup|not been prepared|not prepared yet/.test(text))
    return {
      cause: "This event’s photos have not been prepared for face search.",
      fix: "Ask the Admin to open Organizer → Uploads & Search, prepare the event photos, and wait until the status says Face search is ready.",
    };
  if (/clipboard|copy failed|select and copy/.test(text))
    return {
      cause: "The browser did not allow the app to copy to the clipboard.",
      fix: "Select the displayed link, copy it, and paste it where you want to share it.",
    };
  if (/camera inbox|camera folder|camera photo|camera-file/.test(text))
    return {
      cause:
        "The configured camera folder may be missing or inaccessible, or this file may still be copying.",
      fix: "Check the folder path in backend/api/appsettings.Development.json and make sure the backend account can read it. Let the camera transfer finish before retrying.",
    };
  if (/deletion cleanup is incomplete/.test(text))
    return {
      cause:
        "Some files could not be removed from photo storage. These photos are already hidden from guests and their face-search data has been removed.",
      fix: "Check that the backend can access its photo storage folder. Select the photos marked “Deletion needs retry” and try deleting them again.",
    };
  if (/could not remove the stored file|storage cleanup/.test(text))
    return {
      cause:
        "The backend could not remove this leftover file from photo storage.",
      fix: "Check that the backend can access the photo storage folder, then choose “Retry cleanup.”",
    };
  if (
    /failed to fetch|network|connection refused|could not connect|temporarily unavailable|econnrefused/.test(
      text,
    )
  )
    return {
      cause:
        "The local API or a required service may be stopped or unreachable.",
      fix: "Check that the backend is running. For face search, also start the local AI service, then retry.",
    };
  if (
    /face search|face.index|index photos|ai service|openvino|not been prepared/.test(
      text,
    )
  )
    return {
      cause:
        "The event may not be indexed yet, or the local AI service may not be available.",
      fix: "In Admin, open Uploads & Search and prepare the event photos. If the service is unavailable, start the local AI service and try again.",
    };
  if (
    /401|403|csrf|security token|session|sign.?in|password|unauthorized|forbidden|does not have .*access|not authorized/.test(
      text,
    )
  )
    return {
      cause:
        "Your sign-in session may have expired, or this account may not have permission for this action.",
      fix: "Sign out, sign in again, and retry. Confirm that you are using an Admin account for Admin-only actions.",
    };
  if (/413|too large|5 mb|size limit|payload/.test(text))
    return {
      cause: "The selected file or request is larger than the service allows.",
      fix: "Choose a smaller JPG or PNG image and retry.",
    };
  if (/dimensions are outside|supported range/.test(text))
    return {
      cause:
        "This image’s pixel dimensions exceed the face service’s supported range.",
      fix: "Resize the image to below 40 megapixels, then upload it again or ask the Admin to replace the photo.",
    };
  if (/unsupported|invalid image|jpg|jpeg|png|file type|format/.test(text))
    return {
      cause: "The selected file type or image contents are not supported.",
      fix: "Use a valid JPG or PNG file and retry.",
    };
  if (/postgres|database|sql|migration/.test(text))
    return {
      cause: "The backend could not read or update its database.",
      fix: "Check that PostgreSQL is running and that the backend connection settings are correct, then retry.",
    };
  if (
    /400|validation|already exists|enter a position|different name/.test(text)
  )
    return {
      cause: "One or more values may be missing, invalid, or already in use.",
      fix: "Review the form fields, correct the highlighted value, and try again.",
    };
  if (/500|internal server|server error/.test(text))
    return {
      cause:
        "The backend encountered an unexpected error while handling this action.",
      fix: "Retry once. If it happens again, check the backend terminal for the matching error and share its details with support.",
    };
  return {
    cause:
      "The app could not determine the exact cause from the error returned by the service.",
    fix: "Check that the backend is running, review the information entered, and retry. If it continues, open Technical details and share them with support.",
  };
}

function ErrorNotice({
  message,
  action,
  location,
}: {
  message: string;
  action: string;
  location: string;
}) {
  const diagnosis = diagnoseError(message);
  const safeDetails = message
    .replace(
      /((?:password|token|api[_ -]?key|connectionstrings?)\s*[:=]\s*)[^\s,;]+/gi,
      "$1[hidden]",
    )
    .replace(/([?&](?:token|key|secret|password)=)[^&\s]+/gi, "$1[hidden]");
  return (
    <div className="error-notice" role="alert">
      <div className="error-notice-mark" aria-hidden="true">
        !
      </div>
      <div className="error-notice-content">
        <strong>{action} failed</strong>
        <p>
          <b>Where:</b> {location}
        </p>
        <p>
          <b>Error:</b> {message}
        </p>
        <p>
          <b>Likely cause:</b> {diagnosis.cause}
        </p>
        <p>
          <b>Try this:</b> {diagnosis.fix}
        </p>
        <details>
          <summary>Technical details</summary>
          <code>{safeDetails}</code>
        </details>
      </div>
    </div>
  );
}

const API_BASE = import.meta.env.VITE_API_BASE_URL ?? "http://localhost:5180";
const initialPhotos: Photo[] = [
  {
    id: "p1",
    src: "https://images.unsplash.com/photo-1519741497674-611481863552?auto=format&fit=crop&w=1000&q=85",
    position: "Garden",
    time: "6:42 PM",
    favorite: false,
    name: "Garden lights",
  },
  {
    id: "p2",
    src: "https://images.unsplash.com/photo-1537633552985-df8429e8048b?auto=format&fit=crop&w=1000&q=85",
    position: "Ceremony",
    time: "6:18 PM",
    favorite: false,
    name: "The ceremony",
  },
  {
    id: "p3",
    src: "https://images.unsplash.com/photo-1511285560929-80b456fea0bc?auto=format&fit=crop&w=1000&q=85",
    position: "Garden",
    time: "7:05 PM",
    favorite: false,
    name: "Just married",
  },
  {
    id: "p4",
    src: "https://images.unsplash.com/photo-1464366400600-7168b8af9bc3?auto=format&fit=crop&w=1000&q=85",
    position: "Dinner",
    time: "7:36 PM",
    favorite: false,
    name: "Dinner is served",
  },
  {
    id: "p5",
    src: "https://images.unsplash.com/photo-1529636798458-92182e662485?auto=format&fit=crop&w=1000&q=85",
    position: "Dance floor",
    time: "8:12 PM",
    favorite: false,
    name: "On the dance floor",
  },
  {
    id: "p6",
    src: "https://images.unsplash.com/photo-1519225421980-715cb0215aed?auto=format&fit=crop&w=1000&q=85",
    position: "Ceremony",
    time: "6:31 PM",
    favorite: false,
    name: "A little moment",
  },
  {
    id: "p7",
    src: "https://images.unsplash.com/photo-1507504031003-b417219a0fde?auto=format&fit=crop&w=1000&q=85",
    position: "Garden",
    time: "7:14 PM",
    favorite: false,
    name: "Golden hour",
  },
  {
    id: "p8",
    src: "https://images.unsplash.com/photo-1465495976277-4387d4b0e4a6?auto=format&fit=crop&w=1000&q=85",
    position: "Dinner",
    time: "7:52 PM",
    favorite: false,
    name: "A toast",
  },
  {
    id: "p9",
    src: "https://images.unsplash.com/photo-1511795409834-ef04bbd61622?auto=format&fit=crop&w=1000&q=85",
    position: "Dance floor",
    time: "8:28 PM",
    favorite: false,
    name: "The celebration",
  },
];
const defaultPositions = [
  "All moments",
  "Ceremony",
  "Garden",
  "Dinner",
  "Dance floor",
];

export default function App() {
  const [photos, setPhotos] = useState(initialPhotos);
  const [positionNames, setPositionNames] = useState(defaultPositions);
  const [eventId, setEventId] = useState<string | null>(null);
  const [publicEventToken, setPublicEventToken] = useState(
    () => new URLSearchParams(window.location.search).get("event") || "demo",
  );
  const [apiPositions, setApiPositions] = useState<EventPosition[]>([]);
  const [apiReady, setApiReady] = useState(false);
  const [liveStatus, setLiveStatus] = useState<
    "connecting" | "live" | "reconnecting" | "offline"
  >("offline");
  const [liveNewPhotoCount, setLiveNewPhotoCount] = useState(0);
  const [activePosition, setActivePosition] = useState("All moments");
  const [tab, setTab] = useState<"all" | "favorites">("all");
  const [organizer, setOrganizer] = useState(false);
  const [isAdmin, setIsAdmin] = useState(false);
  const [isPhotographer, setIsPhotographer] = useState(false);
  const [photographerPositions, setPhotographerPositions] = useState<
    EventPosition[]
  >([]);
  const [photographerAccounts, setPhotographerAccounts] = useState<
    PhotographerAccount[]
  >([]);
  const [photographerAssignments, setPhotographerAssignments] = useState<
    PhotographerAssignment[]
  >([]);
  const [selectedPhotographerId, setSelectedPhotographerId] = useState("");
  const [selectedAssignmentPositionId, setSelectedAssignmentPositionId] =
    useState("");
  const [assignmentError, setAssignmentError] = useState("");
  const [assignmentMessage, setAssignmentMessage] = useState("");
  const [assignmentBusy, setAssignmentBusy] = useState(false);
  const [uploadStatus, setUploadStatus] = useState<UploadStatus | null>(null);
  const [adminPhotos, setAdminPhotos] = useState<AdminPhoto[]>([]);
  const [adminPhotoTotal, setAdminPhotoTotal] = useState(0);
  const [adminPhotoPage, setAdminPhotoPage] = useState(1);
  const [selectedAdminPhotoIds, setSelectedAdminPhotoIds] = useState<string[]>(
    [],
  );
  const [allAdminPhotosSelected, setAllAdminPhotosSelected] = useState(false);
  const [photoManagerBusy, setPhotoManagerBusy] = useState(false);
  const [photoManagerMessage, setPhotoManagerMessage] = useState("");
  const [photoManagerError, setPhotoManagerError] = useState("");
  const [storageCleanupIssues, setStorageCleanupIssues] = useState<
    StorageCleanupIssue[]
  >([]);
  const [storageCleanupError, setStorageCleanupError] = useState("");
  const [storageCleanupMessage, setStorageCleanupMessage] = useState("");
  const [storageCleanupBusyId, setStorageCleanupBusyId] = useState("");
  const [automaticPhotoDeletionEnabled, setAutomaticPhotoDeletionEnabled] =
    useState(false);
  const [photoRetentionDays, setPhotoRetentionDays] = useState(2);
  const [retentionBusy, setRetentionBusy] = useState(false);
  const [retentionMessage, setRetentionMessage] = useState("");
  const [cloudinarySettings, setCloudinarySettings] =
    useState<CloudinarySettingsStatus | null>(null);
  const [cloudinaryCloudName, setCloudinaryCloudName] = useState("");
  const [cloudinaryApiKey, setCloudinaryApiKey] = useState("");
  const [cloudinaryApiSecret, setCloudinaryApiSecret] = useState("");
  const [cloudinarySettingsBusy, setCloudinarySettingsBusy] = useState(false);
  const [cloudinarySettingsError, setCloudinarySettingsError] = useState("");
  const [cloudinarySettingsMessage, setCloudinarySettingsMessage] =
    useState("");
  const [accountEmail, setAccountEmail] = useState("");
  const [loginEmail, setLoginEmail] = useState("");
  const [loginPassword, setLoginPassword] = useState("");
  const [authError, setAuthError] = useState("");
  const [authBusy, setAuthBusy] = useState(false);
  const [csrfToken, setCsrfToken] = useState("");
  const [photographerEmail, setPhotographerEmail] = useState("");
  const [photographerInviteUrl, setPhotographerInviteUrl] = useState("");
  const [inviteError, setInviteError] = useState("");
  const [inviteBusy, setInviteBusy] = useState(false);
  const [invitePassword, setInvitePassword] = useState("");
  const [inviteAccepted, setInviteAccepted] = useState(false);
  const [inviteAcceptError, setInviteAcceptError] = useState("");
  const [inviteAcceptBusy, setInviteAcceptBusy] = useState(false);
  const [notice, setNotice] = useState("");
  const [uploadBusy, setUploadBusy] = useState(false);
  const [uploadMessage, setUploadMessage] = useState("");
  const [eventBusy, setEventBusy] = useState(false);
  const [eventDeleteBusy, setEventDeleteBusy] = useState(false);
  const [eventMessage, setEventMessage] = useState("");
  const [eventQrCode, setEventQrCode] = useState("");
  const [eventShareMessage, setEventShareMessage] = useState("");
  const [managedEvents, setManagedEvents] = useState<ManagedEvent[]>([]);
  const [newEventName, setNewEventName] = useState("");
  const [newEventDate, setNewEventDate] = useState("");
  const [newEventLocation, setNewEventLocation] = useState("");
  const [newWatermarkLogo, setNewWatermarkLogo] = useState<File | null>(null);
  const [watermarkLogoPreview, setWatermarkLogoPreview] = useState("");
  const [newWatermarkSize, setNewWatermarkSize] = useState("medium");
  const [newWatermarkPosition, setNewWatermarkPosition] = useState("bottom-right");
  const [newWatermarkOpacity, setNewWatermarkOpacity] = useState(80);
  const [eventWatermark, setEventWatermark] = useState<EventWatermarkSettings>({
    watermarkEnabled: false,
    logoUrl: null,
    watermarkSize: "medium",
    watermarkPosition: "bottom-right",
    watermarkOpacity: 80,
  });
  const [replacementWatermarkLogo, setReplacementWatermarkLogo] = useState<File | null>(null);
  const [replacementWatermarkPreview, setReplacementWatermarkPreview] = useState("");
  const [watermarkSettingsBusy, setWatermarkSettingsBusy] = useState(false);
  const [watermarkSettingsError, setWatermarkSettingsError] = useState("");
  const [watermarkSettingsMessage, setWatermarkSettingsMessage] = useState("");
  const [newEventFaceSearchEnabled, setNewEventFaceSearchEnabled] = useState<boolean | null>(null);
  const [faceSearchEnabled, setFaceSearchEnabled] = useState(true);
  const [faceSearchModeBusy, setFaceSearchModeBusy] = useState(false);
  const [faceSearchModeMessage, setFaceSearchModeMessage] = useState("");
  const [faceSearchModeError, setFaceSearchModeError] = useState("");
  const [newEventBusy, setNewEventBusy] = useState(false);
  const [newEventError, setNewEventError] = useState("");
  const [positionMessage, setPositionMessage] = useState("");
  const [faceSearchConsent, setFaceSearchConsent] = useState(false);
  const [faceSearchBusy, setFaceSearchBusy] = useState(false);
  const [faceMatchIds, setFaceMatchIds] = useState<string[] | null>(null);
  const [faceSearchError, setFaceSearchError] = useState("");
  const [faceIndexBusy, setFaceIndexBusy] = useState(false);
  const [faceIndexStatus, setFaceIndexStatus] =
    useState<FaceIndexStatus | null>(null);
  const [faceIndexMessage, setFaceIndexMessage] = useState("");
  const [faceIndexError, setFaceIndexError] = useState("");
  const [cameraIngestionStatus, setCameraIngestionStatus] =
    useState<CameraIngestionStatus | null>(null);
  const [cameraIngestionError, setCameraIngestionError] = useState("");
  const [cameraIngestionBusy, setCameraIngestionBusy] = useState(false);
  const faceSearchRef = useRef<HTMLInputElement>(null);
  const knownPhotoIdsRef = useRef(new Set<string>());
  const [viewer, setViewer] = useState<Photo | null>(null);
  const [eventName, setEventName] = useState("Sofia & James");
  const [eventDate, setEventDate] = useState("2026-09-14");
  const [eventLocation, setEventLocation] = useState(
    "The Glasshouse, New York",
  );
  const [newPosition, setNewPosition] = useState("Garden");
  const [newPhotosPosition, setNewPhotosPosition] = useState("Garden");
  const indexingFinishedWithoutFaces =
    faceIndexStatus !== null &&
    faceIndexStatus.totalPhotos > 0 &&
    faceIndexStatus.processedPhotos === faceIndexStatus.totalPhotos &&
    faceIndexStatus.facesFound === 0;
  const inputRef = useRef<HTMLInputElement>(null);
  const eventShareUrl = `${window.location.origin}${window.location.pathname}?event=${encodeURIComponent(publicEventToken)}`;
  const retentionDeletionDate = eventDate
    ? (() => {
        const [year, month, day] = eventDate.split("-").map(Number);
        return new Date(Date.UTC(year, month - 1, day + photoRetentionDays + 1))
          .toISOString()
          .slice(0, 10);
      })()
    : "";
  const retentionDeletionDatePassed = Boolean(
    retentionDeletionDate &&
    retentionDeletionDate <= new Date().toISOString().slice(0, 10),
  );

  useEffect(() => {
    let cancelled = false;
    void toDataURL(eventShareUrl, {
      width: 280,
      margin: 2,
      errorCorrectionLevel: "M",
    })
      .then((dataUrl) => {
        if (!cancelled) setEventQrCode(dataUrl);
      })
      .catch(() => {
        if (!cancelled) {
          setEventQrCode("");
          setEventShareMessage(
            "Could not create the QR code. Refresh the page and try again.",
          );
        }
      });
    return () => {
      cancelled = true;
    };
  }, [eventShareUrl]);

  useEffect(() => {
    if (!newWatermarkLogo) {
      setWatermarkLogoPreview("");
      return;
    }
    const preview = URL.createObjectURL(newWatermarkLogo);
    setWatermarkLogoPreview(preview);
    return () => URL.revokeObjectURL(preview);
  }, [newWatermarkLogo]);

  useEffect(() => {
    if (!replacementWatermarkLogo) {
      setReplacementWatermarkPreview("");
      return;
    }
    const preview = URL.createObjectURL(replacementWatermarkLogo);
    setReplacementWatermarkPreview(preview);
    return () => URL.revokeObjectURL(preview);
  }, [replacementWatermarkLogo]);

  const refreshCsrfToken = async () => {
    const response = await fetch(`${API_BASE}/api/auth/csrf`, {
      credentials: "include",
    });
    if (!response.ok)
      throw new Error(
        "Could not start a secure session. Refresh and try again.",
      );
    const result = (await response.json()) as { token: string };
    setCsrfToken(result.token);
    return result.token;
  };

  const loadPhotographerPositions = async () => {
    const response = await fetch(
      `${API_BASE}/api/auth/photographer-assignments`,
      { credentials: "include" },
    );
    if (!response.ok)
      throw new Error("Could not load your assigned upload positions.");
    const assignments = (await response.json()) as MyPhotographerAssignment[];
    const currentEventPositions = assignments
      .filter((assignment) => assignment.eventId === eventId)
      .map((assignment) => ({
        id: assignment.positionId,
        name: assignment.position,
      }));
    setPhotographerPositions(currentEventPositions);
    if (currentEventPositions.length)
      setNewPhotosPosition(currentEventPositions[0].name);
  };

  const loadAdminPhotographerData = async () => {
    const [eventsResponse, photographersResponse, cloudinaryResponse] =
      await Promise.all([
        fetch(`${API_BASE}/api/admin/events`, { credentials: "include" }),
        fetch(`${API_BASE}/api/admin/photographers`, {
          credentials: "include",
        }),
        fetch(`${API_BASE}/api/admin/storage/cloudinary`, {
          credentials: "include",
        }),
      ]);
    if (!eventsResponse.ok || !photographersResponse.ok)
      throw new Error("Could not load events or Photographer accounts.");
    const events = (await eventsResponse.json()) as ManagedEvent[];
    const accounts =
      (await photographersResponse.json()) as PhotographerAccount[];
    if (cloudinaryResponse.ok) {
      const cloudinary =
        (await cloudinaryResponse.json()) as CloudinarySettingsStatus;
      setCloudinarySettings(cloudinary);
      if (cloudinary.cloudName) setCloudinaryCloudName(cloudinary.cloudName);
    }
    setManagedEvents(events);
    setPhotographerAccounts(accounts);
    setSelectedPhotographerId((current) => current || accounts[0]?.id || "");
    if (!eventId) {
      setPhotographerAssignments([]);
      return;
    }
    const [
      assignmentsResponse,
      faceStatusResponse,
      uploadStatusResponse,
      adminPhotosResponse,
      retentionResponse,
      watermarkResponse,
    ] = await Promise.all([
      fetch(
        `${API_BASE}/api/admin/events/${eventId}/photographer-assignments`,
        { credentials: "include" },
      ),
      fetch(`${API_BASE}/api/admin/events/${eventId}/face-index/status`, {
        credentials: "include",
      }),
      fetch(`${API_BASE}/api/admin/events/${eventId}/upload-status`, {
        credentials: "include",
      }),
      fetch(
        `${API_BASE}/api/admin/events/${eventId}/photos?page=1&pageSize=24`,
        { credentials: "include" },
      ),
      fetch(`${API_BASE}/api/admin/events/${eventId}/retention`, {
        credentials: "include",
      }),
      fetch(`${API_BASE}/api/admin/events/${eventId}/watermark`, {
        credentials: "include",
      }),
    ]);
    if (!assignmentsResponse.ok)
      throw new Error(
        "Could not load Photographer assignments for this event.",
      );
    if (faceStatusResponse.ok)
      setFaceIndexStatus((await faceStatusResponse.json()) as FaceIndexStatus);
    if (uploadStatusResponse.ok)
      setUploadStatus((await uploadStatusResponse.json()) as UploadStatus);
    if (adminPhotosResponse.ok) {
      const result = (await adminPhotosResponse.json()) as {
        photos: AdminPhoto[];
        total: number;
        page: number;
      };
      setAdminPhotos(result.photos);
      setAdminPhotoTotal(result.total);
      setAdminPhotoPage(result.page);
      setSelectedAdminPhotoIds([]);
      setAllAdminPhotosSelected(false);
    }
    if (retentionResponse.ok) {
      const retention = (await retentionResponse.json()) as {
        automaticDeletionEnabled: boolean;
        retentionDays: number;
        scheduledDeletionDate: string;
      };
      setAutomaticPhotoDeletionEnabled(retention.automaticDeletionEnabled);
      setPhotoRetentionDays(retention.retentionDays);
    }
    if (watermarkResponse.ok)
      setEventWatermark((await watermarkResponse.json()) as EventWatermarkSettings);
    const assignments =
      (await assignmentsResponse.json()) as PhotographerAssignment[];
    setPhotographerAssignments(assignments);
    setSelectedAssignmentPositionId((current) =>
      apiPositions.some((position) => position.id === current)
        ? current
        : apiPositions[0]?.id || "",
    );
  };

  const applySignedInRoles = async (email: string, roles: string[]) => {
    const admin = roles.includes("Admin");
    const photographer = roles.includes("Photographer") && !admin;
    setAccountEmail(email);
    setIsAdmin(admin);
    setIsPhotographer(photographer);
    setAuthError("");
    if (photographer) await loadPhotographerPositions();
    else if (!admin)
      setAuthError(
        "This account does not have Organizer or Photographer access.",
      );
  };

  const openOrganizer = async () => {
    setOrganizer(true);
    setAuthError("");
    setIsAdmin(false);
    setIsPhotographer(false);
    try {
      await refreshCsrfToken();
      const response = await fetch(`${API_BASE}/api/auth/me`, {
        credentials: "include",
      });
      if (!response.ok) {
        setIsAdmin(false);
        return;
      }
      const result = (await response.json()) as {
        email: string;
        roles: string[];
      };
      await applySignedInRoles(result.email, result.roles);
    } catch (error) {
      setAuthError(
        error instanceof Error
          ? error.message
          : "Could not connect to the sign-in service.",
      );
    }
  };

  const loginOrganizer = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    setAuthBusy(true);
    setAuthError("");
    try {
      const response = await fetch(`${API_BASE}/api/auth/login`, {
        method: "POST",
        credentials: "include",
        headers: {
          "Content-Type": "application/json",
          "X-CSRF-TOKEN": csrfToken,
        },
        body: JSON.stringify({ email: loginEmail, password: loginPassword }),
      });
      if (!response.ok)
        throw new Error("Sign-in failed. Check your email and password.");
      const result = (await response.json()) as {
        email: string;
        roles: string[];
      };
      await refreshCsrfToken();
      setLoginPassword("");
      await applySignedInRoles(result.email, result.roles);
    } catch (error) {
      setAuthError(
        error instanceof Error
          ? error.message
          : "Sign-in failed. Please try again.",
      );
    } finally {
      setAuthBusy(false);
    }
  };

  const logoutOrganizer = async () => {
    try {
      await fetch(`${API_BASE}/api/auth/logout`, {
        method: "POST",
        credentials: "include",
        headers: { "X-CSRF-TOKEN": csrfToken },
      });
    } finally {
      setIsAdmin(false);
      setIsPhotographer(false);
      setPhotographerPositions([]);
      setAccountEmail("");
      setAuthError("You have been signed out.");
      await refreshCsrfToken().catch(() => undefined);
    }
  };

  const createPhotographerInvite = async (
    event: FormEvent<HTMLFormElement>,
  ) => {
    event.preventDefault();
    setInviteBusy(true);
    setInviteError("");
    setPhotographerInviteUrl("");
    try {
      const response = await fetch(
        `${API_BASE}/api/admin/photographer-invitations`,
        {
          method: "POST",
          credentials: "include",
          headers: {
            "Content-Type": "application/json",
            "X-CSRF-TOKEN": csrfToken,
          },
          body: JSON.stringify({ email: photographerEmail }),
        },
      );
      const result = (await response.json().catch(() => null)) as {
        inviteUrl?: string;
        message?: string;
      } | null;
      if (!response.ok || !result?.inviteUrl)
        throw new Error(result?.message ?? "Could not create the invitation.");
      setPhotographerInviteUrl(result.inviteUrl);
      setPhotographerEmail("");
    } catch (error) {
      setInviteError(
        error instanceof Error
          ? error.message
          : "Could not create the invitation.",
      );
    } finally {
      setInviteBusy(false);
    }
  };

  const assignPhotographer = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!eventId || !selectedPhotographerId || !selectedAssignmentPositionId)
      return;
    setAssignmentBusy(true);
    setAssignmentError("");
    setAssignmentMessage("");
    try {
      const response = await fetch(
        `${API_BASE}/api/admin/events/${eventId}/photographer-assignments`,
        {
          method: "POST",
          credentials: "include",
          headers: {
            "Content-Type": "application/json",
            "X-CSRF-TOKEN": csrfToken,
          },
          body: JSON.stringify({
            photographerId: selectedPhotographerId,
            positionId: selectedAssignmentPositionId,
          }),
        },
      );
      const result = (await response.json().catch(() => null)) as {
        message?: string;
      } | null;
      if (!response.ok)
        throw new Error(
          result?.message ?? "Could not assign this Photographer.",
        );
      await loadAdminPhotographerData();
      setAssignmentMessage(
        "Position assigned. The Photographer can now upload to this position.",
      );
    } catch (error) {
      setAssignmentError(
        error instanceof Error
          ? error.message
          : "Could not assign this Photographer.",
      );
    } finally {
      setAssignmentBusy(false);
    }
  };

  const removePhotographerAssignment = async (assignmentId: string) => {
    setAssignmentError("");
    setAssignmentMessage("");
    try {
      const response = await fetch(
        `${API_BASE}/api/admin/photographer-assignments/${assignmentId}`,
        {
          method: "DELETE",
          credentials: "include",
          headers: { "X-CSRF-TOKEN": csrfToken },
        },
      );
      if (!response.ok) throw new Error("Could not remove this assignment.");
      setPhotographerAssignments((current) =>
        current.filter((assignment) => assignment.id !== assignmentId),
      );
      setAssignmentMessage("Assignment removed.");
    } catch (error) {
      setAssignmentError(
        error instanceof Error
          ? error.message
          : "Could not remove this assignment.",
      );
    }
  };

  const acceptPhotographerInvite = async (
    event: FormEvent<HTMLFormElement>,
  ) => {
    event.preventDefault();
    const token = new URLSearchParams(window.location.search).get("invite");
    if (!token) return;
    setInviteAcceptBusy(true);
    setInviteAcceptError("");
    try {
      const tokenValue = await refreshCsrfToken();
      const response = await fetch(`${API_BASE}/api/auth/accept-invitation`, {
        method: "POST",
        credentials: "include",
        headers: {
          "Content-Type": "application/json",
          "X-CSRF-TOKEN": tokenValue,
        },
        body: JSON.stringify({ token, password: invitePassword }),
      });
      const result = (await response.json().catch(() => null)) as {
        message?: string;
      } | null;
      if (!response.ok)
        throw new Error(result?.message ?? "Could not accept this invitation.");
      setInviteAccepted(true);
      setInvitePassword("");
    } catch (error) {
      setInviteAcceptError(
        error instanceof Error
          ? error.message
          : "Could not accept this invitation.",
      );
    } finally {
      setInviteAcceptBusy(false);
    }
  };

  const activateManagedEvent = (event: ManagedEvent) => {
    const url = new URL(window.location.href);
    url.searchParams.set("event", event.publicToken);
    window.history.replaceState(null, "", url);
    setApiReady(false);
    setLiveStatus("offline");
    setLiveNewPhotoCount(0);
    setEventId(null);
    setPhotos([]);
    setApiPositions([]);
    setPositionNames(["All moments"]);
    setAdminPhotos([]);
    setAdminPhotoTotal(0);
    setAdminPhotoPage(1);
    setSelectedAdminPhotoIds([]);
    setAllAdminPhotosSelected(false);
    setUploadStatus(null);
    setFaceIndexStatus(null);
    setPhotographerAssignments([]);
    setAutomaticPhotoDeletionEnabled(false);
    setPhotoRetentionDays(2);
    setRetentionMessage("");
    setFaceMatchIds(null);
    setFaceSearchError("");
    setActivePosition("All moments");
    setTab("all");
    setUploadMessage("");
    setPhotoManagerMessage("");
    setPhotoManagerError("");
    setFaceIndexMessage("");
    setFaceIndexError("");
    setReplacementWatermarkLogo(null);
    setEventWatermark({ watermarkEnabled: false, logoUrl: null, watermarkSize: "medium", watermarkPosition: "bottom-right", watermarkOpacity: 80 });
    setWatermarkSettingsError("");
    setWatermarkSettingsMessage("");
    setPublicEventToken(event.publicToken);
  };

  const selectManagedEvent = (eventIdValue: string) => {
    const selectedEvent = managedEvents.find(
      (item) => item.id === eventIdValue,
    );
    if (selectedEvent) activateManagedEvent(selectedEvent);
  };

  const deleteManagedEvent = async () => {
    if (!eventId || eventDeleteBusy) return;
    const selectedEvent = managedEvents.find((item) => item.id === eventId);
    if (!selectedEvent) return;
    const count = selectedEvent.photoCount ?? 0;
    if (!window.confirm(`Permanently delete “${selectedEvent.name}” and its ${count} photo${count === 1 ? "" : "s"}, watermark logo, previews, and face-search data? This cannot be undone.`)) return;
    setEventDeleteBusy(true);
    setEventMessage("");
    try {
      const csrf = csrfToken || (await refreshCsrfToken());
      const response = await fetch(`${API_BASE}/api/admin/events/${eventId}`, {
        method: "DELETE",
        credentials: "include",
        headers: { "X-CSRF-TOKEN": csrf },
      });
      const result = (await response.json().catch(() => null)) as { message?: string } | null;
      if (!response.ok) throw new Error(result?.message ?? `Could not delete this event (HTTP ${response.status}).`);
      const remaining = managedEvents.filter((item) => item.id !== eventId);
      setManagedEvents(remaining);
      if (remaining.length > 0) activateManagedEvent(remaining[0]);
      else {
        const url = new URL(window.location.href);
        url.searchParams.delete("event");
        window.history.replaceState(null, "", url);
        setEventId(null);
        setPublicEventToken("demo");
        setPhotos([]);
        setAdminPhotos([]);
      }
      setEventMessage(result?.message ?? "Event and its stored files were deleted.");
    } catch (error) {
      setEventMessage(error instanceof Error ? error.message : "Could not delete this event.");
    } finally {
      setEventDeleteBusy(false);
    }
  };

  const saveEventWatermarkSettings = async (removeLogo = false) => {
    if (!eventId || watermarkSettingsBusy) return;
    if (removeLogo && !window.confirm("Remove this event’s watermark logo? Guest downloads will no longer have a watermark.")) return;
    setWatermarkSettingsBusy(true);
    setWatermarkSettingsError("");
    setWatermarkSettingsMessage("");
    try {
      const csrf = csrfToken || (await refreshCsrfToken());
      const formData = new FormData();
      formData.append("watermarkSize", eventWatermark.watermarkSize);
      formData.append("watermarkPosition", eventWatermark.watermarkPosition);
      formData.append("watermarkOpacity", String(eventWatermark.watermarkOpacity));
      formData.append("removeLogo", String(removeLogo));
      if (!removeLogo && replacementWatermarkLogo)
        formData.append("logo", replacementWatermarkLogo);
      const response = await fetch(`${API_BASE}/api/admin/events/${eventId}/watermark`, {
        method: "PUT",
        credentials: "include",
        headers: { "X-CSRF-TOKEN": csrf },
        body: formData,
      });
      const result = (await response.json().catch(() => null)) as
        | (EventWatermarkSettings & { message?: string })
        | null;
      if (!response.ok)
        throw new Error(result?.message ?? `Could not save watermark settings (HTTP ${response.status}).`);
      if (result) setEventWatermark(result);
      setReplacementWatermarkLogo(null);
      setWatermarkSettingsMessage(result?.message ?? "Watermark settings saved. Changes apply to the next guest download.");
    } catch (error) {
      setWatermarkSettingsError(error instanceof Error ? error.message : "Could not save watermark settings.");
    } finally {
      setWatermarkSettingsBusy(false);
    }
  };

  const setCameraIngestion = async (enabled: boolean) => {
    setCameraIngestionBusy(true);
    setCameraIngestionError("");
    try {
      const csrf = csrfToken || (await refreshCsrfToken());
      const positionId =
        apiPositions.find((position) => position.name === newPhotosPosition)
          ?.id ?? apiPositions[0]?.id;
      if (enabled && (!eventId || !positionId))
        throw new Error("Choose an active event and upload position first.");
      const response = await fetch(
        `${API_BASE}/api/admin/camera-ingestion/${enabled ? "start" : "stop"}`,
        {
          method: "POST",
          credentials: "include",
          headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": csrf },
          ...(enabled ? { body: JSON.stringify({ eventId, positionId }) } : {}),
        },
      );
      const result = (await response.json().catch(() => null)) as
        | (CameraIngestionStatus & { message?: string; detail?: string })
        | null;
      if (!response.ok)
        throw new Error(
          result?.message ??
            result?.detail ??
            `Could not ${enabled ? "start" : "stop"} camera uploads (HTTP ${response.status}).`,
        );
      setCameraIngestionStatus(result);
      setNotice(
        enabled
          ? "Camera folder monitoring started."
          : "Camera folder monitoring stopped.",
      );
    } catch (error) {
      setCameraIngestionError(
        error instanceof Error
          ? error.message
          : "Could not update camera folder monitoring.",
      );
    } finally {
      setCameraIngestionBusy(false);
    }
  };

  const createManagedEvent = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (newEventFaceSearchEnabled === null) {
      setNewEventError("Choose whether this event should use face search.");
      return;
    }
    setNewEventBusy(true);
    setNewEventError("");
    try {
      const formData = new FormData();
      formData.append("name", newEventName);
      formData.append("date", newEventDate);
      formData.append("location", newEventLocation);
      formData.append("faceSearchEnabled", String(newEventFaceSearchEnabled));
      formData.append("watermarkSize", newWatermarkSize);
      formData.append("watermarkPosition", newWatermarkPosition);
      formData.append("watermarkOpacity", String(newWatermarkOpacity));
      if (newWatermarkLogo) formData.append("logo", newWatermarkLogo);
      const response = await fetch(`${API_BASE}/api/admin/events`, {
        method: "POST",
        credentials: "include",
        headers: { "X-CSRF-TOKEN": csrfToken },
        body: formData,
      });
      const result = (await response.json().catch(() => null)) as
        | (ManagedEvent & { message?: string })
        | null;
      if (!response.ok || !result?.id || !result.publicToken)
        throw new Error(
          result?.message ??
            "Could not create this event. Check the details and try again.",
        );
      setManagedEvents((current) => [
        result,
        ...current.filter((item) => item.id !== result.id),
      ]);
      setNewEventName("");
      setNewEventDate("");
      setNewEventLocation("");
      setNewEventFaceSearchEnabled(null);
      setNewWatermarkLogo(null);
      setNewWatermarkSize("medium");
      setNewWatermarkPosition("bottom-right");
      setNewWatermarkOpacity(80);
      activateManagedEvent(result);
    } catch (error) {
      setNewEventError(
        error instanceof Error ? error.message : "Could not create this event.",
      );
    } finally {
      setNewEventBusy(false);
    }
  };

  const updateFaceSearchMode = async (enabled: boolean) => {
    if (!eventId || faceSearchModeBusy || enabled === faceSearchEnabled) return;
    const confirmation = enabled
      ? "Turn on face search for this event? The AI service will process existing photos and future uploads."
      : "Turn off face search for this event? This deletes the event’s saved face-search data. Photos stay in the gallery. You can enable face search again later, which will rebuild the data.";
    if (!window.confirm(confirmation)) return;
    setFaceSearchModeBusy(true);
    setFaceSearchModeError("");
    setFaceSearchModeMessage("");
    try {
      const response = await fetch(`${API_BASE}/api/admin/events/${eventId}/face-search`, {
        method: "PUT",
        credentials: "include",
        headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": csrfToken },
        body: JSON.stringify({ enabled }),
      });
      const result = (await response.json().catch(() => null)) as { message?: string; queued?: number } | null;
      if (!response.ok) throw new Error(result?.message ?? "Could not update face-search settings.");
      setFaceSearchEnabled(enabled);
      setManagedEvents((events) => events.map((item) => item.id === eventId ? { ...item, faceSearchEnabled: enabled } : item));
      setFaceIndexStatus(null);
      setFaceSearchModeMessage(enabled
        ? `Face search enabled. ${result?.queued ?? 0} existing photos queued for preparation; new uploads will be processed automatically.`
        : "Face search disabled. Saved face-search data was removed; all photos remain available in the gallery.");
    } catch (error) {
      setFaceSearchModeError(error instanceof Error ? error.message : "Could not update face-search settings.");
    } finally {
      setFaceSearchModeBusy(false);
    }
  };

  const inviteToken = new URLSearchParams(window.location.search).get("invite");

  if (inviteToken)
    return (
      <div className="invite-page">
        <section className="organizer-modal invite-modal">
          <div className="modal-top">
            <div>
              <div className="section-kicker">MOMENTO STUDIO</div>
              <h2>Photographer invite</h2>
            </div>
          </div>
          {inviteAccepted ? (
            <>
              <p className="modal-intro">
                Your Photographer account is ready. You can now sign in with
                your invited email and password.
              </p>
              <button
                className="save-button"
                onClick={() => {
                  window.location.href = "/";
                }}
              >
                Return to gallery <ArrowRight size={16} />
              </button>
            </>
          ) : (
            <>
              <p className="modal-intro">
                Set a password to accept your private invitation. Use at least
                12 characters with uppercase, lowercase, a number, and a symbol.
              </p>
              <form onSubmit={acceptPhotographerInvite}>
                <label className="field-label">
                  Create password
                  <input
                    type="password"
                    autoComplete="new-password"
                    minLength={12}
                    required
                    value={invitePassword}
                    onChange={(e) => setInvitePassword(e.target.value)}
                  />
                </label>
                {inviteAcceptError && (
                  <ErrorNotice
                    message={inviteAcceptError}
                    action="Accept photographer invitation"
                    location="Photographer invitation setup"
                  />
                )}
                <button
                  className="save-button"
                  type="submit"
                  disabled={inviteAcceptBusy}
                >
                  {inviteAcceptBusy ? "Creating account…" : "Accept invitation"}{" "}
                  <ArrowRight size={16} />
                </button>
              </form>
            </>
          )}
        </section>
      </div>
    );

  useEffect(() => {
    let cancelled = false;
    void (async () => {
      try {
        const eventResponse = await fetch(
          `${API_BASE}/api/public/e/${encodeURIComponent(publicEventToken)}`,
        );
        if (!eventResponse.ok) return;
        const event = (await eventResponse.json()) as ApiEvent;
        const photosResponse = await fetch(
          `${API_BASE}/api/public/e/${encodeURIComponent(publicEventToken)}/photos?page=1&pageSize=100`,
        );
        if (!photosResponse.ok || cancelled) return;
        const photoResult = (await photosResponse.json()) as {
          photos: ApiPhoto[];
        };
        setEventId(event.id);
        setPublicEventToken(event.publicToken);
        setEventName(event.name);
        setEventDate(event.date);
        setEventLocation(event.location ?? "");
        setFaceSearchEnabled(event.faceSearchEnabled);
        setApiPositions(event.positions);
        setPositionNames([
          "All moments",
          ...event.positions.map((p) => p.name),
        ]);
        setNewPhotosPosition(event.positions[0]?.name ?? "");
        setNewPosition(event.positions[0]?.name ?? "");
        setPhotos(
          photoResult.photos.map((photo) => ({
            id: photo.id,
            src: `${API_BASE}${photo.thumbnailUrl ?? photo.url}`,
            fullSrc: `${API_BASE}${photo.previewUrl ?? photo.url}`,
            downloadSrc: `${API_BASE}${photo.url}`,
            position: photo.position,
            time: new Date(photo.uploadedAt).toLocaleTimeString([], {
              hour: "numeric",
              minute: "2-digit",
            }),
            favorite: false,
            name: photo.fileName,
          })),
        );
        setApiReady(true);
      } catch {
        // Keep the sample gallery available while the local API is stopped.
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [publicEventToken]);

  useEffect(() => {
    if (!organizer || !isAdmin) return;
    void loadAdminPhotographerData().catch((error) =>
      setPhotoManagerError(
        error instanceof Error
          ? error.message
          : "Could not load event management data.",
      ),
    );
  }, [organizer, isAdmin, eventId]);

  useEffect(() => {
    if (!organizer || !isAdmin) return;
    let cancelled = false;
    const refresh = async () => {
      try {
        const response = await fetch(`${API_BASE}/api/admin/camera-ingestion`, {
          credentials: "include",
        });
        if (!response.ok || cancelled) return;
        setCameraIngestionStatus(
          (await response.json()) as CameraIngestionStatus,
        );
      } catch {
        /* Leave the latest camera status visible while the API reconnects. */
      }
    };
    void refresh();
    const timer = window.setInterval(() => void refresh(), 2500);
    return () => {
      cancelled = true;
      window.clearInterval(timer);
    };
  }, [organizer, isAdmin]);

  useEffect(() => {
    if (!organizer || !isAdmin || !eventId) return;
    const refreshStatus = async () => {
      try {
        const [uploadResponse, faceResponse] = await Promise.all([
          fetch(`${API_BASE}/api/admin/events/${eventId}/upload-status`, {
            credentials: "include",
          }),
          fetch(`${API_BASE}/api/admin/events/${eventId}/face-index/status`, {
            credentials: "include",
          }),
        ]);
        if (uploadResponse.ok)
          setUploadStatus((await uploadResponse.json()) as UploadStatus);
        if (faceResponse.ok)
          setFaceIndexStatus((await faceResponse.json()) as FaceIndexStatus);
      } catch {
        /* Keep the last known status while the API is unavailable. */
      }
    };
    const timer = window.setInterval(() => void refreshStatus(), 5000);
    return () => window.clearInterval(timer);
  }, [organizer, isAdmin, eventId]);

  const visiblePhotos = useMemo(() => {
    const filtered = photos.filter(
      (p) =>
        (faceMatchIds === null || faceMatchIds.includes(p.id)) &&
        (activePosition === "All moments" || p.position === activePosition) &&
        (tab === "all" || p.favorite),
    );
    if (faceMatchIds !== null)
      filtered.sort(
        (a, b) => faceMatchIds.indexOf(a.id) - faceMatchIds.indexOf(b.id),
      );
    return filtered;
  }, [photos, activePosition, tab, faceMatchIds]);
  useEffect(() => {
    knownPhotoIdsRef.current = new Set(photos.map((photo) => photo.id));
  }, [photos]);

  useEffect(() => {
    if (!apiReady || !eventId) return;
    let stopped = false;
    let retryTimer = 0;
    const connection = new HubConnectionBuilder()
      .withUrl(
        `${API_BASE}/hubs/event?eventToken=${encodeURIComponent(publicEventToken)}`,
      )
      .withAutomaticReconnect()
      .configureLogging(LogLevel.Error)
      .build();

    const syncLatestPhotos = async () => {
      const response = await fetch(
        `${API_BASE}/api/public/e/${encodeURIComponent(publicEventToken)}/photos?page=1&pageSize=100`,
      );
      if (!response.ok) return;
      const result = (await response.json()) as { photos: ApiPhoto[] };
      const latest = result.photos.map(
        (photo): Photo => ({
          id: photo.id,
          src: `${API_BASE}${photo.thumbnailUrl ?? photo.url}`,
          fullSrc: `${API_BASE}${photo.previewUrl ?? photo.url}`,
          downloadSrc: `${API_BASE}${photo.url}`,
          position: photo.position,
          time: new Date(photo.uploadedAt).toLocaleTimeString([], {
            hour: "numeric",
            minute: "2-digit",
          }),
          favorite: false,
          name: photo.fileName,
        }),
      );
      const latestIds = new Set(latest.map((photo) => photo.id));
      setPhotos((current) => {
        const currentById = new Map(current.map((photo) => [photo.id, photo]));
        const refreshed = latest.map((photo) => ({
          ...photo,
          favorite: currentById.get(photo.id)?.favorite ?? false,
        }));
        knownPhotoIdsRef.current = new Set([
          ...current.map((photo) => photo.id),
          ...latestIds,
        ]);
        return [
          ...refreshed,
          ...current.filter((photo) => !latestIds.has(photo.id)),
        ];
      });
    };

    connection.on("PhotoAdded", (added: ApiPhoto) => {
      if (knownPhotoIdsRef.current.has(added.id)) return;
      knownPhotoIdsRef.current.add(added.id);
      setPhotos((current) => [
        {
          id: added.id,
          src: `${API_BASE}${added.thumbnailUrl ?? added.url}`,
          fullSrc: `${API_BASE}${added.previewUrl ?? added.url}`,
          downloadSrc: `${API_BASE}${added.url}`,
          position: added.position,
          time: new Date(added.uploadedAt).toLocaleTimeString([], {
            hour: "numeric",
            minute: "2-digit",
          }),
          favorite: false,
          name: added.fileName,
        },
        ...current,
      ]);
      setLiveNewPhotoCount((count) => count + 1);
    });
    connection.onreconnecting(() => setLiveStatus("reconnecting"));
    connection.onreconnected(async () => {
      setLiveStatus("live");
      try {
        await syncLatestPhotos();
      } catch {
        /* Keep the current gallery if refresh fails during reconnect. */
      }
    });
    let connect: () => Promise<void>;
    connection.onclose(() => {
      if (!stopped) {
        setLiveStatus("offline");
        retryTimer = window.setTimeout(() => void connect(), 5000);
      }
    });
    connect = async () => {
      if (stopped) return;
      setLiveStatus("connecting");
      try {
        await connection.start();
        if (!stopped) {
          setLiveStatus("live");
          try {
            await syncLatestPhotos();
          } catch {
            /* Keep existing gallery photos if the catch-up request fails. */
          }
        }
      } catch {
        if (!stopped) {
          setLiveStatus("offline");
          retryTimer = window.setTimeout(() => void connect(), 5000);
        }
      }
    };
    void connect();
    return () => {
      stopped = true;
      window.clearTimeout(retryTimer);
      void connection.stop();
    };
  }, [apiReady, eventId, publicEventToken]);
  const favoriteCount = photos.filter((p) => p.favorite).length;
  const toggleFavorite = (id: string) =>
    setPhotos((current) =>
      current.map((p) => (p.id === id ? { ...p, favorite: !p.favorite } : p)),
    );
  const refreshPhotoManager = async (append = false) => {
    if (!eventId) return;
    const page = append ? adminPhotoPage + 1 : 1;
    const [
      statusResponse,
      photosResponse,
      faceStatusResponse,
      cleanupResponse,
    ] = await Promise.all([
      fetch(`${API_BASE}/api/admin/events/${eventId}/upload-status`, {
        credentials: "include",
      }),
      fetch(
        `${API_BASE}/api/admin/events/${eventId}/photos?page=${page}&pageSize=24`,
        { credentials: "include" },
      ),
      fetch(`${API_BASE}/api/admin/events/${eventId}/face-index/status`, {
        credentials: "include",
      }),
      fetch(`${API_BASE}/api/admin/events/${eventId}/storage-cleanup-issues`, {
        credentials: "include",
      }),
    ]);
    if (!statusResponse.ok || !photosResponse.ok)
      throw new Error("Could not refresh photo status. Try again.");
    const status = (await statusResponse.json()) as UploadStatus;
    const result = (await photosResponse.json()) as {
      photos: AdminPhoto[];
      total: number;
      page: number;
    };
    if (cleanupResponse.ok) {
      const cleanupResult = (await cleanupResponse.json()) as {
        issues: StorageCleanupIssue[];
      };
      setStorageCleanupIssues(cleanupResult.issues);
      setStorageCleanupError("");
    } else {
      const cleanupResult = (await cleanupResponse
        .json()
        .catch(() => null)) as { message?: string; detail?: string } | null;
      setStorageCleanupError(
        cleanupResult?.message ??
          cleanupResult?.detail ??
          `Could not load storage cleanup issues (HTTP ${cleanupResponse.status}).`,
      );
    }
    if (faceStatusResponse.ok)
      setFaceIndexStatus((await faceStatusResponse.json()) as FaceIndexStatus);
    setUploadStatus(status);
    setAdminPhotoTotal(result.total);
    setAdminPhotoPage(page);
    setAdminPhotos((current) =>
      append ? [...current, ...result.photos] : result.photos,
    );
    if (!append) {
      setSelectedAdminPhotoIds([]);
      setAllAdminPhotosSelected(false);
    }
  };
  const savePhotoRetention = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!eventId) return;
    setRetentionBusy(true);
    setRetentionMessage("");
    try {
      const response = await fetch(
        `${API_BASE}/api/admin/events/${eventId}/retention`,
        {
          method: "PUT",
          credentials: "include",
          headers: {
            "Content-Type": "application/json",
            "X-CSRF-TOKEN": csrfToken,
          },
          body: JSON.stringify({
            automaticDeletionEnabled: automaticPhotoDeletionEnabled,
            retentionDays: photoRetentionDays,
          }),
        },
      );
      const result = (await response.json().catch(() => null)) as {
        message?: string;
        scheduledDeletionDate?: string;
      } | null;
      if (!response.ok)
        throw new Error(
          result?.message ?? "Could not save photo cleanup settings.",
        );
      setRetentionMessage(
        automaticPhotoDeletionEnabled
          ? `Automatic deletion is on. Photos are scheduled for removal on or after ${new Date(`${result?.scheduledDeletionDate ?? retentionDeletionDate}T12:00:00Z`).toLocaleDateString()}. The cleanup checks hourly.`
          : "Automatic cleanup is off. Photos will stay until an Admin deletes them.",
      );
    } catch (error) {
      setRetentionMessage(
        error instanceof Error
          ? error.message
          : "Could not save photo cleanup settings.",
      );
    } finally {
      setRetentionBusy(false);
    }
  };
  const saveCloudinarySettings = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    setCloudinarySettingsBusy(true);
    setCloudinarySettingsError("");
    setCloudinarySettingsMessage("");
    try {
      const csrf = csrfToken || (await refreshCsrfToken());
      const response = await fetch(`${API_BASE}/api/admin/storage/cloudinary`, {
        method: "PUT",
        credentials: "include",
        headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": csrf },
        body: JSON.stringify({
          cloudName: cloudinaryCloudName,
          apiKey: cloudinaryApiKey,
          apiSecret: cloudinaryApiSecret,
        }),
      });
      const result = (await response.json().catch(() => null)) as {
        message?: string;
      } | null;
      if (!response.ok)
        throw new Error(
          result?.message ??
            `Could not save Cloudinary settings (HTTP ${response.status}).`,
        );
      setCloudinaryApiKey("");
      setCloudinaryApiSecret("");
      setCloudinarySettingsMessage(
        result?.message ?? "Cloudinary settings saved.",
      );
      const statusResponse = await fetch(
        `${API_BASE}/api/admin/storage/cloudinary`,
        { credentials: "include" },
      );
      if (statusResponse.ok)
        setCloudinarySettings(
          (await statusResponse.json()) as CloudinarySettingsStatus,
        );
    } catch (error) {
      setCloudinarySettingsError(
        error instanceof Error
          ? error.message
          : "Could not save Cloudinary settings.",
      );
    } finally {
      setCloudinarySettingsBusy(false);
    }
  };
  const deleteSelectedPhotos = async () => {
    if (!eventId || (!allAdminPhotosSelected && !selectedAdminPhotoIds.length))
      return;
    const count = allAdminPhotosSelected
      ? adminPhotoTotal
      : selectedAdminPhotoIds.length;
    const confirmation = allAdminPhotosSelected
      ? `Delete all ${count} photos in this event permanently? Their stored image files and face-search data will also be removed.`
      : `Delete ${count} selected photo${count === 1 ? "" : "s"} permanently? Their stored image files and face-search data will also be removed.`;
    if (!window.confirm(confirmation)) return;
    setPhotoManagerBusy(true);
    setPhotoManagerError("");
    setPhotoManagerMessage(
      `Deleting ${allAdminPhotosSelected ? "all event photos" : `${count} selected photo${count === 1 ? "" : "s"}`}…`,
    );
    try {
      const response = await fetch(
        `${API_BASE}/api/admin/events/${eventId}/photos/delete`,
        {
          method: "POST",
          credentials: "include",
          headers: {
            "Content-Type": "application/json",
            "X-CSRF-TOKEN": csrfToken,
          },
          body: JSON.stringify(
            allAdminPhotosSelected
              ? { deleteAll: true }
              : { photoIds: selectedAdminPhotoIds },
          ),
        },
      );
      const result = (await response.json().catch(() => null)) as {
        deleted?: number;
        failed?: { id: string; fileName: string; error: string }[];
        message?: string;
      } | null;
      if (!response.ok)
        throw new Error(
          result?.message ??
            `Could not delete photos (HTTP ${response.status}).`,
        );
      const failed = result?.failed ?? [];
      const failedIds = failed.map((item) => item.id);
      setPhotos((current) =>
        current.filter(
          (photo) =>
            !(
              allAdminPhotosSelected || selectedAdminPhotoIds.includes(photo.id)
            ),
        ),
      );
      await refreshPhotoManager();
      if (failed.length) {
        setSelectedAdminPhotoIds(failedIds);
        setAllAdminPhotosSelected(false);
        const names = failed.map((item) => item.fileName).join(", ");
        setPhotoManagerError(
          `Deletion cleanup is incomplete for ${names}. These photos are hidden from guests and their face-search data has been removed. They remain selected; check photo storage access, then retry deletion.`,
        );
        setPhotoManagerMessage("");
      } else {
        setPhotoManagerMessage(
          `${result?.deleted ?? count} photo${(result?.deleted ?? count) === 1 ? "" : "s"} deleted. Their image files and face-search data were removed too.`,
        );
      }
    } catch (error) {
      setPhotoManagerError(
        error instanceof Error
          ? error.message
          : "Could not delete selected photos.",
      );
      setPhotoManagerMessage("");
    } finally {
      setPhotoManagerBusy(false);
    }
  };
  const retryStorageCleanup = async (issue: StorageCleanupIssue) => {
    setStorageCleanupBusyId(issue.id);
    setStorageCleanupError("");
    setStorageCleanupMessage("");
    try {
      const csrf = csrfToken || (await refreshCsrfToken());
      const response = await fetch(
        `${API_BASE}/api/admin/storage-cleanup-issues/${issue.id}/retry`,
        {
          method: "POST",
          credentials: "include",
          headers: { "X-CSRF-TOKEN": csrf },
        },
      );
      const result = (await response.json().catch(() => null)) as {
        message?: string;
        detail?: string;
      } | null;
      if (!response.ok)
        throw new Error(
          result?.message ??
            result?.detail ??
            `Could not remove the stored file (HTTP ${response.status}).`,
        );
      await refreshPhotoManager();
      setStorageCleanupMessage(
        `Removed the leftover storage file for ${issue.fileName}.`,
      );
    } catch (error) {
      setStorageCleanupError(
        error instanceof Error
          ? error.message
          : "Could not remove the leftover storage file.",
      );
    } finally {
      setStorageCleanupBusyId("");
    }
  };
  const uploadFiles = async (event: ChangeEvent<HTMLInputElement>) => {
    const files = Array.from(event.target.files ?? []).filter((file) =>
      ["image/jpeg", "image/png"].includes(file.type),
    );
    const invalid = (event.target.files?.length ?? 0) - files.length;
    if (invalid)
      setNotice(
        `${invalid} file${invalid > 1 ? "s were" : " was"} skipped. Choose JPG or PNG images.`,
      );
    event.target.value = "";
    if (files.length) {
      setUploadBusy(true);
      setUploadMessage(
        `Starting upload of ${files.length} photo${files.length === 1 ? "" : "s"}…`,
      );
      try {
        const uploadPositions = isPhotographer
          ? photographerPositions
          : apiPositions;
        const position = uploadPositions.find(
          (p) => p.name === newPhotosPosition,
        );
        if (apiReady && eventId && position) {
          const added: Photo[] = [];
          const failures: string[] = [];
          for (const [index, file] of files.entries()) {
            setUploadMessage(
              `Uploading ${index + 1} of ${files.length}: ${file.name}`,
            );
            const form = new FormData();
            form.append("file", file);
            const response = await fetch(
              `${API_BASE}/api/events/${eventId}/uploads?positionId=${position.id}`,
              {
                method: "POST",
                credentials: "include",
                headers: { "X-CSRF-TOKEN": csrfToken },
                body: form,
              },
            );
            if (!response.ok) {
              const result = (await response.json().catch(() => null)) as {
                message?: string;
              } | null;
              failures.push(
                `${file.name}: ${result?.message ?? `Upload failed (HTTP ${response.status}).`}`,
              );
              continue;
            }
            const result = (await response.json()) as ApiPhoto;
            added.push({
              id: result.id,
              src: `${API_BASE}${result.thumbnailUrl ?? result.url}`,
              fullSrc: `${API_BASE}${result.previewUrl ?? result.url}`,
              downloadSrc: `${API_BASE}${result.url}`,
              position: result.position,
              time: "Just now",
              favorite: false,
              name: result.fileName,
            });
          }
          if (added.length) {
            added.forEach((photo) => knownPhotoIdsRef.current.add(photo.id));
            setPhotos((current) => [
              ...added.filter(
                (photo) =>
                  !current.some((existing) => existing.id === photo.id),
              ),
              ...current,
            ]);
          }
          const summary = `${added.length} of ${files.length} photo${files.length > 1 ? "s" : ""} saved to ${newPhotosPosition}.`;
          setUploadMessage(
            failures.length
              ? `${summary} ${failures.join(" ")}`
              : `${summary} You can continue uploading or close this panel.`,
          );
          setNotice(
            failures.length
              ? `${added.length ? summary : "No photos were saved."} ${failures.join(" ")}`
              : summary,
          );
        } else {
          const added = files.map((file) => ({
            id: crypto.randomUUID(),
            src: URL.createObjectURL(file),
            position: newPhotosPosition,
            time: "Just now",
            favorite: false,
            name: file.name,
            local: true,
          }));
          setPhotos((current) => [...added, ...current]);
          setNotice(
            `${files.length} photo${files.length > 1 ? "s" : ""} added to ${newPhotosPosition}. Start the API to save uploads between sessions.`,
          );
          setUploadMessage(
            `${files.length} photo${files.length > 1 ? "s were" : " was"} added in preview only. Start the local API to save them between sessions.`,
          );
        }
      } catch (error) {
        const message =
          error instanceof Error
            ? error.message
            : "Check that the local API is running, then try again.";
        setUploadMessage(`Upload stopped. ${message}`);
        setNotice(`Upload stopped. ${message}`);
      } finally {
        setUploadBusy(false);
        if (isAdmin && apiReady) {
          try {
            await refreshPhotoManager();
          } catch {
            /* Upload summary remains visible; Admin can refresh when needed. */
          }
        }
      }
    }
  };
  const downloadPhoto = (photo: Photo) => {
    const a = document.createElement("a");
    a.href = photo.downloadSrc ?? photo.fullSrc ?? photo.src;
    a.download = `${photo.name.replace(/ /g, "-").toLowerCase()}.jpg`;
    a.click();
  };
  const downloadAll = () => {
    visiblePhotos.forEach((p, i) =>
      window.setTimeout(() => downloadPhoto(p), i * 250),
    );
    setNotice(`Started downloading ${visiblePhotos.length} photos.`);
  };
  const searchByFace = async (event: ChangeEvent<HTMLInputElement>) => {
    const file = event.target.files?.[0];
    event.target.value = "";
    if (!file) return;
    if (!faceSearchConsent) {
      setFaceSearchError("Please agree to the privacy notice first.");
      return;
    }
    if (
      !["image/jpeg", "image/png"].includes(file.type) ||
      file.size > 5 * 1024 * 1024
    ) {
      setFaceSearchError("Choose a JPG or PNG image up to 5 MB.");
      return;
    }
    setFaceSearchBusy(true);
    setFaceSearchError("");
    try {
      const csrf = await refreshCsrfToken();
      const form = new FormData();
      form.append("file", file);
      form.append("consent", "true");
      const response = await fetch(
        `${API_BASE}/api/public/e/${encodeURIComponent(publicEventToken)}/face-search`,
        {
          method: "POST",
          credentials: "include",
          headers: { "X-CSRF-TOKEN": csrf },
          body: form,
        },
      );
      const result = (await response.json().catch(() => null)) as {
        matches?: {
          id: string;
          fileName: string;
          position: string;
          uploadedAt: string;
          thumbnailUrl: string;
          previewUrl: string;
          url: string;
        }[];
        message?: string;
        detail?: string;
      } | null;
      if (!response.ok)
        throw new Error(
          result?.message ??
            result?.detail ??
            "Face search failed. Please try again.",
        );
      const matches = result?.matches ?? [];
      setFaceMatchIds(matches.map((match) => match.id));
      setPhotos((current) => {
        const matchedPhotos = matches.map(
          (match): Photo => ({
            id: match.id,
            src: `${API_BASE}${match.thumbnailUrl}`,
            fullSrc: `${API_BASE}${match.previewUrl}`,
            downloadSrc: `${API_BASE}${match.url}`,
            position: match.position,
            time: new Date(match.uploadedAt).toLocaleTimeString([], {
              hour: "numeric",
              minute: "2-digit",
            }),
            favorite:
              current.find((photo) => photo.id === match.id)?.favorite ?? false,
            name: match.fileName,
          }),
        );
        const matchedIds = new Set(matches.map((match) => match.id));
        return [
          ...matchedPhotos,
          ...current.filter((photo) => !matchedIds.has(photo.id)),
        ];
      });
      setTab("all");
      setActivePosition("All moments");
      const responseMessage = result?.message ?? "";
      setFaceSearchError(
        responseMessage.includes("not been prepared")
          ? "These photos need setup first. Ask the Admin to click Organizer (top right) → Index event photos. When the status says “Face search is ready,” try again."
          : matches.length === 0
            ? "Search complete: no likely matches were found in the indexed photos. Try a clear, front-facing photo in good light."
            : `Search complete: ${matches.length} likely match${matches.length === 1 ? "" : "es"} shown in the gallery.${responseMessage ? ` ${responseMessage}` : ""}`,
      );
      document
        .getElementById("gallery")
        ?.scrollIntoView({ behavior: "smooth" });
    } catch (error) {
      setFaceSearchError(
        error instanceof Error ? error.message : "Could not search this event.",
      );
    } finally {
      setFaceSearchBusy(false);
    }
  };
  const indexEventFaces = async () => {
    if (!eventId) return;
    setFaceIndexBusy(true);
    setFaceIndexError("");
    setFaceIndexMessage(
      `Starting face indexing for ${faceIndexStatus?.totalPhotos ?? "the"} event photos. Keep this panel open.`,
    );
    let finished = false;
    const pollProgress = async () => {
      while (!finished) {
        await new Promise((resolve) => window.setTimeout(resolve, 1200));
        if (finished) break;
        try {
          const statusResponse = await fetch(
            `${API_BASE}/api/admin/events/${eventId}/face-index/status`,
            { credentials: "include" },
          );
          if (!statusResponse.ok) continue;
          const status = (await statusResponse.json()) as FaceIndexStatus;
          setFaceIndexStatus(status);
          if (status.running)
            setFaceIndexMessage(
              `Processing photos: ${status.processedPhotos} of ${status.totalPhotos} complete (${status.failedPhotos} failed so far). Keep this panel open.`,
            );
        } catch {
          /* Retain the most recent progress shown. */
        }
      }
    };
    const progressPolling = pollProgress();
    try {
      const csrf = csrfToken || (await refreshCsrfToken());
      const response = await fetch(
        `${API_BASE}/api/admin/events/${eventId}/face-index`,
        {
          method: "POST",
          credentials: "include",
          headers: { "X-CSRF-TOKEN": csrf },
        },
      );
      const result = (await response.json().catch(() => null)) as {
        indexed?: number;
        failed?: number;
        total?: number;
        facesFound?: number;
        message?: string;
      } | null;
      if (!response.ok)
        throw new Error(
          result?.message ??
            `Could not index photos (HTTP ${response.status}).`,
        );
      const statusResponse = await fetch(
        `${API_BASE}/api/admin/events/${eventId}/face-index/status`,
        { credentials: "include" },
      );
      if (statusResponse.ok)
        setFaceIndexStatus((await statusResponse.json()) as FaceIndexStatus);
      setFaceIndexMessage(
        result?.message ??
          `Finished: processed ${result?.indexed ?? 0} of ${result?.total ?? 0} photos and found ${result?.facesFound ?? 0} faces${result?.failed ? `; ${result.failed} photos failed` : ""}.`,
      );
    } catch (error) {
      setFaceIndexError(
        error instanceof Error
          ? error.message
          : "Could not prepare face search.",
      );
    } finally {
      finished = true;
      await progressPolling;
      setFaceIndexBusy(false);
    }
  };
  const saveEvent = async () => {
    setEventBusy(true);
    setEventMessage("Saving event details…");
    try {
      if (apiReady && eventId) {
        const response = await fetch(`${API_BASE}/api/events/${eventId}`, {
          method: "PUT",
          credentials: "include",
          headers: {
            "Content-Type": "application/json",
            "X-CSRF-TOKEN": csrfToken,
          },
          body: JSON.stringify({
            name: eventName,
            date: eventDate,
            location: eventLocation,
          }),
        });
        if (!response.ok)
          throw new Error(
            "Could not save event details. Check your connection and try again.",
          );
        setManagedEvents((current) =>
          current.map((item) =>
            item.id === eventId
              ? {
                  ...item,
                  name: eventName,
                  date: eventDate,
                  location: eventLocation,
                }
              : item,
          ),
        );
        setNotice("Event details saved.");
      } else
        setNotice(
          "Event details updated for this preview session. Start the API to save them.",
        );
      setOrganizer(false);
    } catch (error) {
      setEventMessage(
        error instanceof Error
          ? error.message
          : "Could not save event details.",
      );
    } finally {
      setEventBusy(false);
    }
  };

  const addPosition = async () => {
    const name = newPosition.trim();
    if (!name) {
      setPositionMessage("Enter a position name first.");
      return;
    }
    if (positionNames.includes(name)) {
      setPositionMessage(
        "That position already exists. Choose a different name.",
      );
      return;
    }
    setPositionMessage("Adding position…");
    try {
      if (apiReady && eventId) {
        const response = await fetch(
          `${API_BASE}/api/events/${eventId}/positions`,
          {
            method: "POST",
            credentials: "include",
            headers: {
              "Content-Type": "application/json",
              "X-CSRF-TOKEN": csrfToken,
            },
            body: JSON.stringify({ name }),
          },
        );
        if (!response.ok)
          throw new Error(
            "Could not add this position. Check the name and try again.",
          );
        const created = (await response.json()) as EventPosition;
        setApiPositions((current) => [...current, created]);
      }
      setPositionNames((current) => [...current, name]);
      setNewPhotosPosition(name);
      setNewPosition("");
      setPositionMessage(
        apiReady
          ? `“${name}” is saved and selected for uploads.`
          : `“${name}” is added for this preview session only.`,
      );
    } catch (error) {
      setPositionMessage(
        error instanceof Error ? error.message : "Could not add this position.",
      );
    }
  };

  return (
    <div className="app-shell">
      <header className="topbar">
        <a className="brand" href="#top" aria-label="Momento home">
          <span className="brand-mark">
            <Camera size={18} />
          </span>
          <span>
            momento<span className="brand-dot">.</span>
          </span>
        </a>
        <div className="topbar-right">
          <span className="live-indicator">
            <i />
            {apiReady ? "Connected to local API" : "Preview gallery"}
          </span>
          <button
            className="organizer-link"
            onClick={() => void openOrganizer()}
          >
            Organizer <ArrowRight size={15} />
          </button>
          <button className="mobile-menu" aria-label="Open menu">
            <Menu size={20} />
          </button>
        </div>
      </header>
      <main id="top">
        <section className="hero">
          <div className="hero-shade" />
          <div className="hero-content">
            <div className="eyebrow">
              <span className="eyebrow-line" />A DAY TO REMEMBER
              <span className="eyebrow-line" />
            </div>
            <h1>{eventName}</h1>
            <p className="event-meta">
              {new Date(`${eventDate}T12:00:00`).toLocaleDateString("en-US", {
                weekday: "long",
                month: "long",
                day: "numeric",
                year: "numeric",
              })}
              <span className="meta-dot">·</span> {eventLocation}
            </p>
            <div className="hero-rule" />
            <p className="hero-note">
              All the little moments, collected in one place.
            </p>
            <button
              className="hero-cta"
              onClick={() =>
                document
                  .getElementById("gallery")
                  ?.scrollIntoView({ behavior: "smooth" })
              }
            >
              Explore the gallery <ArrowDownToLine size={16} />
            </button>
          </div>
          <div className="hero-counter">
            <span className="live-pulse" /> {apiReady ? "LIVE" : "PREVIEW"}{" "}
            <span className="counter-divider" />
            {photos.length.toString().padStart(2, "0")} MOMENTS
          </div>
        </section>
        <section className="gallery-section" id="gallery">
          <div className="gallery-heading">
            <div>
              <div className="section-kicker">
                <Sparkles size={13} /> THE GALLERY
              </div>
              <h2>
                Every moment, <em>beautifully kept.</em>
              </h2>
              <p className="gallery-subtitle">
                A little look back at a very lovely day.
              </p>
              <p
                className={`realtime-state realtime-${liveStatus}`}
                role="status"
              >
                <i />
                {liveStatus === "live"
                  ? "Live updates on"
                  : liveStatus === "reconnecting"
                    ? "Reconnecting to live updates…"
                    : liveStatus === "connecting"
                      ? "Connecting to live updates…"
                      : "Live updates unavailable · refresh to check for new photos"}
              </p>
            </div>
            <button
              className="download-all"
              onClick={downloadAll}
              disabled={!visiblePhotos.length}
            >
              <Download size={16} /> Download all
            </button>
          </div>
          {liveNewPhotoCount > 0 && (
            <div className="live-photo-notice" role="status" aria-live="polite">
              <span>
                {liveNewPhotoCount} new photo
                {liveNewPhotoCount === 1 ? " is" : "s are"} available
                {faceMatchIds !== null
                  ? " since your search. They may need Admin indexing before face search can find them."
                  : " in the event gallery."}
              </span>
              <button
                onClick={() => {
                  setLiveNewPhotoCount(0);
                  if (faceMatchIds !== null)
                    document
                      .querySelector(".find-banner")
                      ?.scrollIntoView({ behavior: "smooth" });
                  else {
                    setTab("all");
                    setActivePosition("All moments");
                    document
                      .getElementById("gallery")
                      ?.scrollIntoView({ behavior: "smooth" });
                  }
                }}
              >
                {faceMatchIds !== null ? "Search again" : "Show newest photos"}
              </button>
            </div>
          )}
          {notice && (
            <div className="notice">
              <Check size={16} />
              {notice}
              <button aria-label="Dismiss" onClick={() => setNotice("")}>
                <X size={16} />
              </button>
            </div>
          )}
          <div className="gallery-controls">
            <div className="gallery-tabs">
              <button
                className={tab === "all" ? "tab active" : "tab"}
                onClick={() => setTab("all")}
              >
                All moments <span>{photos.length}</span>
              </button>
              <button
                className={tab === "favorites" ? "tab active" : "tab"}
                onClick={() => setTab("favorites")}
              >
                Favorites <span>{favoriteCount || ""}</span>
              </button>
            </div>
            <div className="control-right">
              <SlidersHorizontal size={15} />
              <select
                aria-label="Filter by position"
                value={activePosition}
                onChange={(e) => setActivePosition(e.target.value)}
              >
                {positionNames.map((p) => (
                  <option key={p}>{p}</option>
                ))}
              </select>
              <ChevronDown size={14} className="select-chevron" />
            </div>
          </div>
          <div className="position-chips">
            {positionNames.map((p) => (
              <button
                key={p}
                className={activePosition === p ? "chip selected" : "chip"}
                onClick={() => setActivePosition(p)}
              >
                {p}
              </button>
            ))}
          </div>
          {visiblePhotos.length ? (
            <div className="photo-grid">
              {visiblePhotos.map((photo, i) => (
                <article className={`photo-card card-${i % 6}`} key={photo.id}>
                  <button
                    className="photo-open"
                    onClick={() => setViewer(photo)}
                    aria-label={`View ${photo.name}`}
                  >
                    <img
                      src={photo.src}
                      loading="lazy"
                      alt={photo.name}
                      onError={(event) => {
                        const image = event.currentTarget;
                        const step = Number(image.dataset.fallbackStep ?? 0);
                        const fallback = step === 0 ? photo.fullSrc : step === 1 ? photo.downloadSrc : undefined;
                        image.dataset.fallbackStep = String(step + 1);
                        if (fallback && image.src !== fallback) image.src = fallback;
                        else image.style.visibility = "hidden";
                      }}
                    />
                    <span className="photo-hover">
                      <Search size={18} /> View photo
                    </span>
                  </button>
                  <button
                    className={
                      photo.favorite
                        ? "favorite-button favorited"
                        : "favorite-button"
                    }
                    aria-label={
                      photo.favorite
                        ? "Remove from favorites"
                        : "Add to favorites"
                    }
                    onClick={() => toggleFavorite(photo.id)}
                  >
                    <Heart
                      size={17}
                      fill={photo.favorite ? "currentColor" : "none"}
                    />
                  </button>
                  <div className="photo-caption">
                    <div>
                      <strong>{photo.name}</strong>
                      <span>
                        {photo.position} <i>·</i> {photo.time}
                      </span>
                    </div>
                    <button
                      aria-label="Download photo"
                      onClick={() => downloadPhoto(photo)}
                    >
                      <Download size={16} />
                    </button>
                  </div>
                </article>
              ))}
            </div>
          ) : (
            <div className="empty-state">
              <Heart size={25} />
              <h3>
                {tab === "favorites"
                  ? "No favorites yet"
                  : activePosition === "All moments"
                    ? "No photos yet"
                    : `No photos in ${activePosition} yet`}
              </h3>
              <p>
                {tab === "favorites"
                  ? "Tap the heart on a photo to keep it close."
                  : "Photos uploaded to this event will appear here."}
              </p>
              {tab === "favorites" && (
                <button onClick={() => setTab("all")}>
                  Back to all moments
                </button>
              )}
            </div>
          )}
          <div className="gallery-end">
            <span />
            <p>That’s all the moments for now</p>
            <span />
          </div>
        </section>
        {faceSearchEnabled && <section className="find-banner">
          <div className="find-icon">
            <Camera size={22} />
          </div>
          <div className="face-search-content">
            <div className="section-kicker">A LITTLE SOMETHING FOR YOU</div>
            <h3>
              Looking for <em>your</em> moments?
            </h3>
            <p>
              Choose a clear photo of yourself to find event photos that may
              include you.
            </p>
            <label className="face-consent">
              <input
                type="checkbox"
                checked={faceSearchConsent}
                onChange={(e) => setFaceSearchConsent(e.target.checked)}
              />{" "}
              I agree to process this photo in memory for this search. It won’t
              be saved or used to train a model.
            </label>
            {faceSearchBusy && (
              <p className="workflow-message" role="status" aria-live="polite">
                Searching this event’s prepared photos. Your selected photo is
                used for this search only.
              </p>
            )}
            {faceSearchError &&
              (faceSearchError.startsWith("Search complete:") ? (
                <p
                  className="face-search-error success"
                  role="status"
                  aria-live="polite"
                >
                  {faceSearchError}
                </p>
              ) : (
                <ErrorNotice
                  message={faceSearchError}
                  action="Search for event photos"
                  location="Guest gallery → Face search"
                />
              ))}
          </div>
          <input
            ref={faceSearchRef}
            className="visually-hidden"
            type="file"
            accept="image/jpeg,image/png"
            onChange={searchByFace}
          />
          <button
            disabled={faceSearchBusy || !faceSearchConsent}
            onClick={() => faceSearchRef.current?.click()}
          >
            {faceSearchBusy ? "Searching…" : "Find my photos"}{" "}
            <Search size={16} />
          </button>
          {faceMatchIds !== null && (
            <button
              className="face-clear"
              onClick={() => {
                setFaceMatchIds(null);
                setFaceSearchError("");
              }}
            >
              Show all photos
            </button>
          )}
          <p className="face-disclaimer">
            Matches are best-effort; lighting, angle, and photo quality can
            affect results.
          </p>
        </section>}
      </main>
      <footer>
        <a className="brand footer-brand" href="#top">
          <span className="brand-mark">
            <Camera size={16} />
          </span>
          <span>
            momento<span className="brand-dot">.</span>
          </span>
        </a>
        <span>Made with love, for the moments that matter.</span>
        <span className="footer-right">
          PRIVATE EVENT GALLERY <i>·</i> {eventName.toUpperCase()}
        </span>
      </footer>

      {organizer && (
        <div
          className="modal-backdrop"
          onMouseDown={(e) =>
            e.target === e.currentTarget && setOrganizer(false)
          }
        >
          <section
            className={`organizer-modal${isAdmin ? " admin-dashboard-modal" : ""}`}
          >
            <div className="modal-top">
              <div>
                <div className="section-kicker">MOMENTO STUDIO</div>
                <h2>
                  {isAdmin
                    ? "Admin dashboard"
                    : isPhotographer
                      ? "Photographer uploads"
                      : "Organizer sign in"}
                </h2>
              </div>
              <button
                className="icon-button"
                onClick={() => setOrganizer(false)}
                aria-label="Close"
              >
                <X size={19} />
              </button>
            </div>
            {!isAdmin && !isPhotographer ? (
              <form onSubmit={loginOrganizer}>
                <p className="modal-intro">
                  Sign in with the private account shared by your event Admin.
                </p>
                <label className="field-label">
                  Email
                  <input
                    type="email"
                    autoComplete="username"
                    required
                    value={loginEmail}
                    onChange={(e) => setLoginEmail(e.target.value)}
                  />
                </label>
                <label className="field-label">
                  Password
                  <input
                    type="password"
                    autoComplete="current-password"
                    required
                    value={loginPassword}
                    onChange={(e) => setLoginPassword(e.target.value)}
                  />
                </label>
                {authError &&
                  (/signed out/i.test(authError) ? (
                    <p className="workflow-message" role="status">
                      {authError}
                    </p>
                  ) : (
                    <ErrorNotice
                      message={authError}
                      action="Sign in"
                      location="Organizer sign-in panel"
                    />
                  ))}
                <button
                  className="save-button"
                  type="submit"
                  disabled={authBusy}
                >
                  {authBusy ? "Signing in…" : "Sign in"}{" "}
                  <ArrowRight size={16} />
                </button>
                <p className="upload-footnote">
                  Organizer and Photographer accounts are private. Ask your
                  event Admin for access.
                </p>
              </form>
            ) : isPhotographer ? (
              <>
                <div className="position-row">
                  <div>
                    <strong>{accountEmail}</strong>
                    <span>Signed in as Photographer</span>
                  </div>
                  <button
                    className="position-add"
                    onClick={() => void logoutOrganizer()}
                  >
                    Sign out
                  </button>
                </div>
                <p className="modal-intro">
                  1. Choose your assigned position. 2. Select JPG or PNG photos.
                  3. Wait here until the upload summary says they are saved.
                </p>
                {photographerPositions.length ? (
                  <>
                    <label className="field-label">
                      Assigned upload position
                      <select
                        value={newPhotosPosition}
                        onChange={(e) => setNewPhotosPosition(e.target.value)}
                      >
                        {photographerPositions.map((position) => (
                          <option key={position.id} value={position.name}>
                            {position.name}
                          </option>
                        ))}
                      </select>
                    </label>
                    <button
                      className="upload-drop"
                      disabled={uploadBusy}
                      onClick={() => inputRef.current?.click()}
                    >
                      <span className="upload-icon">
                        <CloudUpload size={21} />
                      </span>
                      <strong>
                        {uploadBusy
                          ? "Uploading photos…"
                          : "Choose photos to upload"}
                      </strong>
                      <span>JPG or PNG · choose multiple files</span>
                      <span className="upload-browse">
                        <ImagePlus size={15} /> Browse files
                      </span>
                    </button>
                    <input
                      ref={inputRef}
                      className="visually-hidden"
                      type="file"
                      accept="image/jpeg,image/png"
                      multiple
                      onChange={uploadFiles}
                    />
                    {uploadMessage &&
                      (/(Upload stopped|Upload failed|No photos were saved|failed \()/i.test(
                        uploadMessage,
                      ) ? (
                        <ErrorNotice
                          message={uploadMessage}
                          action="Upload photos"
                          location={
                            isAdmin
                              ? "Admin dashboard → Event setup → Photo upload"
                              : "Photographer uploads → Photo upload"
                          }
                        />
                      ) : (
                        <p
                          className="workflow-message"
                          role="status"
                          aria-live="polite"
                        >
                          {uploadMessage}
                        </p>
                      ))}
                    <div className="upload-footnote">
                      <span className="preview-tag">ASSIGNED POSITIONS</span>
                      Uploads are limited to the event positions shown above.
                    </div>
                  </>
                ) : (
                  <div className="invite-empty">
                    You don’t have upload positions assigned yet. Ask the Admin
                    to assign you to this event.
                  </div>
                )}
              </>
            ) : (
              <>
                <div className="admin-dashboard">
                  <div className="admin-account-bar">
                    <div>
                      <strong>{accountEmail}</strong>
                      <span>Administrator account · signed in</span>
                    </div>
                    <button
                      className="position-add"
                      onClick={() => void logoutOrganizer()}
                    >
                      Sign out
                    </button>
                  </div>
                  <p className="modal-intro">
                    Manage events, guest access, uploads, photos, face search,
                    and photographer permissions from one place.
                  </p>
                  <nav
                    className="admin-dashboard-nav"
                    aria-label="Admin dashboard sections"
                  >
                    <a href="#admin-events">Events</a>
                    <a href="#admin-sharing">Guest access</a>
                    <a href="#admin-uploads">Uploads &amp; face search</a>
                    <a href="#admin-photos">Photo controls</a>
                    <a href="#admin-team">Photographers</a>
                    <a href="#admin-details">Event setup</a>
                  </nav>
                  <div className="admin-dashboard-grid">
                    <section
                      className="admin-dashboard-section"
                      id="admin-events"
                    >
                      <div className="admin-section-heading">
                        <span>01 · EVENTS</span>
                        <h3>Event management</h3>
                        <p>
                          Switch between event galleries or create a new event.
                        </p>
                      </div>
                      <div className="invite-section event-manager">
                        <div className="position-row">
                          <div>
                            <strong>Manage events</strong>
                            <span>Choose which event you are updating.</span>
                          </div>
                        </div>
                        <label className="field-label">
                          Current event
                          <select
                            value={eventId ?? ""}
                            disabled={
                              faceIndexBusy ||
                              uploadBusy ||
                              eventBusy ||
                              photoManagerBusy ||
                              retentionBusy
                            }
                            onChange={(event) =>
                              selectManagedEvent(event.target.value)
                            }
                          >
                            <option value="" disabled>
                              Choose an event
                            </option>
                            {managedEvents.map((managedEvent) => (
                              <option
                                key={managedEvent.id}
                                value={managedEvent.id}
                              >
                                {managedEvent.name} ·{" "}
                                {managedEvent.photoCount ?? 0} photos
                              </option>
                            ))}
                          </select>
                        </label>
                        {eventId && (
                          <button
                            className="delete-photos-button"
                            type="button"
                            disabled={eventDeleteBusy || eventBusy || uploadBusy || photoManagerBusy || retentionBusy || faceIndexBusy}
                            onClick={() => void deleteManagedEvent()}
                          >
                            {eventDeleteBusy ? "Deleting event and stored files…" : "Delete this event and all its files"}
                          </button>
                        )}
                        {eventId && (
                          <div className="face-index-panel">
                            <div className="section-kicker"><Sparkles size={13} /> EVENT PHOTO EXPERIENCE</div>
                            <h3>{faceSearchEnabled ? "Gallery + face search" : "Gallery only"}</h3>
                            <p className="face-index-help">
                              {faceSearchEnabled
                                ? "Photos appear in the gallery independently of AI. Face search also processes event photos in the background."
                                : "Photos upload and appear in the guest gallery without calling the AI service or creating face-search data."}
                            </p>
                            <button className="position-add" type="button" disabled={faceSearchModeBusy}
                              onClick={() => void updateFaceSearchMode(!faceSearchEnabled)}>
                              {faceSearchModeBusy ? "Saving…" : faceSearchEnabled ? "Turn off face search" : "Turn on face search"}
                            </button>
                            {faceSearchModeMessage && <p className="workflow-message" role="status">{faceSearchModeMessage}</p>}
                            {faceSearchModeError && <ErrorNotice message={faceSearchModeError} action="Update event photo experience" location="Admin dashboard → Event management → Photo experience" />}
                          </div>
                        )}
                        <form
                          className="event-create-form"
                          onSubmit={createManagedEvent}
                        >
                          <div className="event-create-fields">
                            <label className="field-label">
                              New event name
                              <input
                                required
                                maxLength={160}
                                value={newEventName}
                                onChange={(event) =>
                                  setNewEventName(event.target.value)
                                }
                                placeholder="e.g. Priya and Arjun’s wedding"
                              />
                            </label>
                            <label className="field-label">
                              Date
                              <input
                                type="date"
                                required
                                value={newEventDate}
                                onChange={(event) =>
                                  setNewEventDate(event.target.value)
                                }
                              />
                            </label>
                            <label className="field-label">
                              Location
                              <input
                                maxLength={256}
                                value={newEventLocation}
                                onChange={(event) =>
                                  setNewEventLocation(event.target.value)
                                }
                                placeholder="Optional"
                              />
                            </label>
                          </div>
                          <label className="field-label">
                            Photo experience
                            <select required value={newEventFaceSearchEnabled === null ? "" : newEventFaceSearchEnabled ? "ai" : "gallery"}
                              onChange={(event) => setNewEventFaceSearchEnabled(event.target.value === "ai")}>
                              <option value="" disabled>Choose how this event handles photos</option>
                              <option value="gallery">Gallery only · AI is not used</option>
                              <option value="ai">Gallery + face search · AI prepares photos</option>
                            </select>
                          </label>
                          <div className="event-create-fields">
                            <label className="field-label">
                              Watermark logo (optional)
                              <input type="file" accept="image/png,image/jpeg"
                                onChange={(event) => setNewWatermarkLogo(event.target.files?.[0] ?? null)} />
                              <span>PNG or JPG, up to 2 MB. Uploading a logo turns the watermark on automatically. Transparent PNG is recommended.</span>
                            </label>
                            {watermarkLogoPreview && (
                              <div className="watermark-logo-preview">
                                <img src={watermarkLogoPreview} alt="Watermark logo preview" />
                              </div>
                            )}
                          </div>
                          <div className="event-create-fields">
                            <label className="field-label">
                              Logo size
                              <select value={newWatermarkSize} onChange={(event) => setNewWatermarkSize(event.target.value)}>
                                <option value="small">Small · about 12% of the photo</option>
                                <option value="medium">Medium · about 20% of the photo</option>
                                <option value="large">Large · about 28% of the photo</option>
                              </select>
                            </label>
                            <label className="field-label">
                              Logo position
                              <select value={newWatermarkPosition} onChange={(event) => setNewWatermarkPosition(event.target.value)}>
                                <option value="bottom-right">Bottom right</option>
                                <option value="bottom-left">Bottom left</option>
                                <option value="top-right">Top right</option>
                                <option value="top-left">Top left</option>
                              </select>
                            </label>
                          </div>
                          {newWatermarkLogo && (
                            <label className="field-label">
                              Download watermark opacity · {newWatermarkOpacity}%
                              <input
                                type="range"
                                min="10"
                                max="100"
                                step="5"
                                value={newWatermarkOpacity}
                                onChange={(event) => setNewWatermarkOpacity(Number(event.target.value))}
                              />
                              <span>Lower opacity makes the logo more transparent; guests see clean photos and the watermark is added only to downloads.</span>
                            </label>
                          )}
                          <button
                            className="position-add"
                            type="submit"
                            disabled={
                              newEventBusy ||
                              faceIndexBusy ||
                              uploadBusy ||
                              eventBusy ||
                              photoManagerBusy ||
                              retentionBusy
                            }
                          >
                            {newEventBusy ? "Creating event…" : "Create event"}{" "}
                            <ArrowRight size={14} />
                          </button>
                        </form>
                        {newEventError && (
                          <ErrorNotice
                            message={newEventError}
                            action="Create event"
                            location="Admin dashboard → Event management"
                          />
                        )}
                        <p className="upload-footnote">
                          Each event gets its own guest link, photos, positions,
                          face-search index, and retention settings. New events
                          start with a “General” upload position.
                        </p>
                      </div>
                    </section>
                    <section
                      className="admin-dashboard-section"
                      id="admin-sharing"
                    >
                      <div className="admin-section-heading">
                        <span>02 · GUEST ACCESS</span>
                        <h3>Share the gallery</h3>
                        <p>
                          Give guests this link or let them scan the QR code.
                        </p>
                      </div>
                      <div className="invite-section event-share">
                        <div className="event-share-content">
                          {eventQrCode ? (
                            <img
                              className="event-qr-code"
                              src={eventQrCode}
                              alt={`QR code for ${eventName} guest gallery`}
                            />
                          ) : (
                            <div className="event-qr-pending" role="status">
                              Creating QR code…
                            </div>
                          )}
                          <div className="event-share-details">
                            <label className="field-label">
                              Guest gallery link
                              <input
                                readOnly
                                value={eventShareUrl}
                                onFocus={(e) => e.currentTarget.select()}
                              />
                            </label>
                            <div className="event-share-actions">
                              <button
                                className="position-add"
                                onClick={() =>
                                  void navigator.clipboard
                                    .writeText(eventShareUrl)
                                    .then(() =>
                                      setEventShareMessage(
                                        "Guest gallery link copied.",
                                      ),
                                    )
                                    .catch(() =>
                                      setEventShareMessage(
                                        "Copy failed. Select and copy the link above.",
                                      ),
                                    )
                                }
                              >
                                <Copy size={14} /> Copy link
                              </button>
                              {eventQrCode && (
                                <a
                                  className="position-add event-qr-download"
                                  href={eventQrCode}
                                  download={`${
                                    eventName
                                      .replace(/[^a-z0-9]+/gi, "-")
                                      .replace(/^-|-$/g, "")
                                      .toLowerCase() || "event"
                                  }-gallery-qr.png`}
                                >
                                  <Download size={14} /> Download QR code
                                </a>
                              )}
                            </div>
                            <p className="upload-footnote">
                              The QR code is generated in this browser. A
                              localhost link works only on this computer; to
                              share it with guests on other devices, the app
                              needs to be hosted on a network or public address.
                            </p>
                            {eventShareMessage &&
                              (/could not|failed/i.test(eventShareMessage) ? (
                                <ErrorNotice
                                  message={eventShareMessage}
                                  action="Share guest gallery"
                                  location="Admin dashboard → Guest access → QR code and link"
                                />
                              ) : (
                                <p
                                  className="workflow-message"
                                  role="status"
                                  aria-live="polite"
                                >
                                  {eventShareMessage}
                                </p>
                              ))}
                          </div>
                        </div>
                      </div>
                    </section>
                    <section
                      className="admin-dashboard-section"
                      id="admin-uploads"
                    >
                      <div className="admin-section-heading">
                        <span>03 · UPLOADS &amp; SEARCH</span>
                        <h3>Upload and face search status</h3>
                        <p>
                          New photos appear in the guest gallery immediately.
                          Face search preparation then runs automatically in the
                          background.
                        </p>
                      </div>
                      <div className="invite-section upload-dashboard">
                        <div className="position-row">
                          <div>
                            <strong>Photo upload status</strong>
                            <span>
                              {uploadStatus?.total ?? 0} photos in this event
                            </span>
                          </div>
                          <button
                            className="position-add"
                            onClick={() =>
                              void refreshPhotoManager().catch((error) =>
                                setPhotoManagerError(error.message),
                              )
                            }
                          >
                            Refresh
                          </button>
                        </div>
                        <div className="upload-status-grid">
                          <div>
                            <strong>{uploadStatus?.readyForGuests ?? 0}</strong>
                            <span>Ready for guests</span>
                          </div>
                          <div>
                            <strong>{uploadStatus?.processing ?? 0}</strong>
                            <span>Processing upload</span>
                          </div>
                          <div>
                            <strong>{uploadStatus?.uploaded ?? 0}</strong>
                            <span>Waiting for face search</span>
                          </div>
                          <div>
                            <strong>{uploadStatus?.pending ?? 0}</strong>
                            <span>Pending upload</span>
                          </div>
                          <div
                            className={
                              uploadStatus?.failed ? "has-failures" : ""
                            }
                          >
                            <strong>{uploadStatus?.failed ?? 0}</strong>
                            <span>Upload failed</span>
                          </div>
                          <div
                            className={
                              uploadStatus?.faceIndexFailed
                                ? "has-failures"
                                : ""
                            }
                          >
                            <strong>
                              {uploadStatus?.faceIndexFailed ?? 0}
                            </strong>
                            <span>Face search needs retry</span>
                          </div>
                          <div
                            className={
                              uploadStatus?.deletionPending
                                ? "has-failures"
                                : ""
                            }
                          >
                            <strong>
                              {uploadStatus?.deletionPending ?? 0}
                            </strong>
                            <span>Deletion needs retry</span>
                          </div>
                        </div>
                        <p className="upload-footnote">
                          An indexing problem does not remove a photo from the
                          guest gallery. A photo marked “Deletion needs retry”
                          is hidden from guests and has no face-search data;
                          select it below to retry removing its stored files.
                        </p>
                      </div>
                    </section>
                    <section
                      className="admin-dashboard-section"
                      id="admin-photos"
                    >
                      <div className="admin-section-heading">
                        <span>04 · PHOTO CONTROLS</span>
                        <h3>Photo management</h3>
                        <p>
                          Remove selected photos and control how long event
                          photos are retained.
                        </p>
                      </div>
                      <div className="invite-section cloudinary-settings">
                        <div className="position-row">
                          <div>
                            <strong>Cloudinary photo storage</strong>
                            <span>
                              {cloudinarySettings?.configured
                                ? `Connected account: ${cloudinarySettings.cloudName} · ${cloudinarySettings.apiKeyHint}`
                                : "Not configured · new uploads currently use local storage"}
                            </span>
                          </div>
                          <span
                            className={`storage-provider-badge ${cloudinarySettings?.configured ? "is-cloud" : ""}`}
                          >
                            {cloudinarySettings?.configured
                              ? "Cloudinary"
                              : "Local storage"}
                          </span>
                        </div>
                        <p className="upload-footnote">
                          Enter your Cloudinary account details below. The API
                          secret is encrypted by the backend and never shown
                          again. New uploads use Cloudinary after saving;
                          existing photos stay where they are. Cloudinary Free
                          accepts images up to 10 MB.
                        </p>
                        <form
                          className="cloudinary-settings-form"
                          onSubmit={saveCloudinarySettings}
                        >
                          <label className="field-label">
                            Cloud name
                            <input
                              required
                              maxLength={128}
                              value={cloudinaryCloudName}
                              onChange={(event) =>
                                setCloudinaryCloudName(event.target.value)
                              }
                              autoComplete="off"
                              placeholder="Your Cloudinary cloud name"
                            />
                          </label>
                          <label className="field-label">
                            API key
                            <input
                              required
                              maxLength={256}
                              value={cloudinaryApiKey}
                              onChange={(event) =>
                                setCloudinaryApiKey(event.target.value)
                              }
                              autoComplete="off"
                              placeholder="Cloudinary API key"
                            />
                          </label>
                          <label className="field-label">
                            API secret
                            <input
                              required
                              maxLength={512}
                              type="password"
                              value={cloudinaryApiSecret}
                              onChange={(event) =>
                                setCloudinaryApiSecret(event.target.value)
                              }
                              autoComplete="new-password"
                              placeholder="Cloudinary API secret"
                            />
                          </label>
                          <button
                            className="position-add"
                            type="submit"
                            disabled={cloudinarySettingsBusy}
                          >
                            {cloudinarySettingsBusy
                              ? "Saving securely…"
                              : "Save Cloudinary settings"}
                          </button>
                        </form>
                        {cloudinarySettingsError && (
                          <ErrorNotice
                            message={cloudinarySettingsError}
                            action="Save Cloudinary settings"
                            location="Admin dashboard → Photo controls → Cloudinary photo storage"
                          />
                        )}
                        {cloudinarySettingsMessage && (
                          <p
                            className="workflow-message"
                            role="status"
                            aria-live="polite"
                          >
                            {cloudinarySettingsMessage}
                          </p>
                        )}
                      </div>
                      <div className="invite-section photo-retention">
                        <div className="position-row">
                          <div>
                            <strong>Automatic photo deletion</strong>
                            <span>
                              New events keep photos for 2 days after the event
                              by default. You can extend retention for this
                              event.
                            </span>
                          </div>
                        </div>
                        <form
                          className="photo-retention-form"
                          onSubmit={savePhotoRetention}
                        >
                          <label className="retention-toggle">
                            <input
                              type="checkbox"
                              checked={automaticPhotoDeletionEnabled}
                              onChange={(event) =>
                                setAutomaticPhotoDeletionEnabled(
                                  event.target.checked,
                                )
                              }
                            />
                            <span>Turn on automatic deletion</span>
                          </label>
                          <label className="field-label retention-period">
                            Keep photos after event for
                            <select
                              value={photoRetentionDays}
                              onChange={(event) =>
                                setPhotoRetentionDays(
                                  Number(event.target.value),
                                )
                              }
                            >
                              <option value={2}>2 days (default)</option>
                              <option value={3}>3 days</option>
                              <option value={4}>4 days</option>
                              <option value={7}>7 days</option>
                              <option value={14}>14 days</option>
                            </select>
                          </label>
                          <button
                            className="position-add"
                            type="submit"
                            disabled={retentionBusy}
                          >
                            {retentionBusy
                              ? "Saving…"
                              : "Save retention settings"}
                          </button>
                        </form>
                        <p className="upload-footnote">
                          The event date is treated as day one: with 2 days
                          selected, photos stay available through the next two
                          calendar days and become eligible for permanent
                          deletion on{" "}
                          {retentionDeletionDate
                            ? new Date(
                                `${retentionDeletionDate}T12:00:00Z`,
                              ).toLocaleDateString()
                            : "the scheduled date"}
                          . When enabled, cleanup checks hourly and removes the
                          photos, stored files, and face-search data.
                        </p>
                        {automaticPhotoDeletionEnabled &&
                          retentionDeletionDatePassed && (
                            <div className="retention-warning" role="status">
                              <strong>
                                Warning: photos may be deleted soon
                              </strong>
                              <p>
                                This event’s retention date has passed. If you
                                save with automatic deletion on, all its photos
                                may be removed during the next hourly cleanup.
                                Turn automatic deletion off and save to keep the
                                photos.
                              </p>
                            </div>
                          )}
                        {retentionMessage &&
                          (/could not|failed|error|unable/i.test(
                            retentionMessage,
                          ) ? (
                            <ErrorNotice
                              message={retentionMessage}
                              action="Save photo cleanup settings"
                              location="Admin dashboard → Photo controls → Automatic photo deletion"
                            />
                          ) : (
                            <p
                              className="workflow-message"
                              role="status"
                              aria-live="polite"
                            >
                              {retentionMessage}
                            </p>
                          ))}
                      </div>
                      <div className="invite-section photo-manager">
                        <div className="position-row">
                          <div>
                            <strong>Manage event photos</strong>
                            <span>
                              Select photos to remove them from this event.
                              Deletions also remove stored image files and
                              face-search data.
                            </span>
                          </div>
                          <button
                            className="position-add"
                            onClick={() =>
                              void refreshPhotoManager().catch((error) =>
                                setPhotoManagerError(error.message),
                              )
                            }
                          >
                            Refresh
                          </button>
                        </div>
                        <div className="photo-manager-actions">
                          <button
                            className="position-add"
                            onClick={() => {
                              setAllAdminPhotosSelected(false);
                              setSelectedAdminPhotoIds(
                                adminPhotos
                                  .slice(0, 100)
                                  .map((photo) => photo.id),
                              );
                            }}
                            disabled={!adminPhotos.length}
                          >
                            Select loaded
                          </button>
                          <button
                            className="position-add"
                            onClick={() => {
                              setSelectedAdminPhotoIds([]);
                              setAllAdminPhotosSelected(true);
                            }}
                            disabled={
                              !adminPhotoTotal || allAdminPhotosSelected
                            }
                          >
                            Select all event photos ({adminPhotoTotal})
                          </button>
                          <button
                            className="position-add"
                            onClick={() => {
                              setSelectedAdminPhotoIds([]);
                              setAllAdminPhotosSelected(false);
                            }}
                            disabled={
                              !allAdminPhotosSelected &&
                              !selectedAdminPhotoIds.length
                            }
                          >
                            Clear selection
                          </button>
                          <button
                            className="delete-photos-button"
                            onClick={() => void deleteSelectedPhotos()}
                            disabled={
                              (!allAdminPhotosSelected &&
                                !selectedAdminPhotoIds.length) ||
                              selectedAdminPhotoIds.length > 100 ||
                              photoManagerBusy
                            }
                          >
                            {photoManagerBusy
                              ? "Deleting…"
                              : allAdminPhotosSelected
                                ? `Delete all photos (${adminPhotoTotal})`
                                : `Delete selected (${selectedAdminPhotoIds.length})`}
                          </button>
                        </div>
                        {allAdminPhotosSelected && (
                          <p className="upload-footnote" role="status">
                            All {adminPhotoTotal} photos in this event are
                            selected, including photos not loaded on this page.
                          </p>
                        )}
                        {photoManagerError && (
                          <ErrorNotice
                            message={photoManagerError}
                            action="Manage event photos"
                            location="Admin dashboard → Photo controls → Photo list"
                          />
                        )}
                        {photoManagerMessage && (
                          <p
                            className="workflow-message"
                            role="status"
                            aria-live="polite"
                          >
                            {photoManagerMessage}
                          </p>
                        )}
                        {adminPhotos.length ? (
                          <div className="admin-photo-list">
                            {adminPhotos.map((photo) => (
                              <label
                                className="admin-photo-item"
                                key={photo.id}
                              >
                                <input
                                  type="checkbox"
                                  checked={
                                    allAdminPhotosSelected ||
                                    selectedAdminPhotoIds.includes(photo.id)
                                  }
                                  disabled={
                                    allAdminPhotosSelected ||
                                    (!selectedAdminPhotoIds.includes(
                                      photo.id,
                                    ) &&
                                      selectedAdminPhotoIds.length >= 100)
                                  }
                                  onChange={(event) =>
                                    setSelectedAdminPhotoIds((current) =>
                                      event.target.checked
                                        ? [...current, photo.id]
                                        : current.filter(
                                            (id) => id !== photo.id,
                                          ),
                                    )
                                  }
                                />
                                {photo.status === "DeletionPending" ? (
                                  <span className="admin-photo-deleting">
                                    Files are being removed
                                  </span>
                                ) : (
                                  <img
                                    src={`${API_BASE}${photo.thumbnailUrl}`}
                                    alt=""
                                  />
                                )}
                                <span className="admin-photo-copy">
                                  <strong>{photo.fileName}</strong>
                                  <small>
                                    {photo.position} ·{" "}
                                    {new Date(
                                      photo.uploadedAt,
                                    ).toLocaleString()}
                                  </small>
                                  <small
                                    className={`photo-status status-${photo.status.toLowerCase()}`}
                                  >
                                    {photo.status === "Indexed"
                                      ? "Ready for guests"
                                      : photo.status === "Uploaded"
                                        ? "Uploaded · preparing face search"
                                        : photo.status === "FaceIndexFailed"
                                          ? "Face search needs retry"
                                          : photo.status === "DeletionPending"
                                            ? "Deletion needs retry"
                                            : photo.status}
                                  </small>
                                </span>
                              </label>
                            ))}
                          </div>
                        ) : (
                          <p className="upload-footnote">
                            No uploaded photos are available to manage yet.
                          </p>
                        )}
                        {adminPhotos.length < adminPhotoTotal && (
                          <button
                            className="load-more-photos"
                            disabled={photoManagerBusy}
                            onClick={() =>
                              void refreshPhotoManager(true).catch((error) =>
                                setPhotoManagerError(error.message),
                              )
                            }
                          >
                            Load more photos ({adminPhotos.length} of{" "}
                            {adminPhotoTotal})
                          </button>
                        )}
                      </div>
                      <div className="storage-cleanup-panel">
                        <div className="position-row">
                          <div>
                            <strong>Storage cleanup issues</strong>
                            <span>
                              {storageCleanupIssues.length
                                ? `${storageCleanupIssues.length} leftover file${storageCleanupIssues.length === 1 ? "" : "s"} need attention.`
                                : "No leftover files need cleanup."}
                            </span>
                          </div>
                          <button
                            className="position-add"
                            onClick={() =>
                              void refreshPhotoManager().catch((error) =>
                                setStorageCleanupError(error.message),
                              )
                            }
                          >
                            Refresh
                          </button>
                        </div>
                        {storageCleanupError && (
                          <ErrorNotice
                            message={storageCleanupError}
                            action="Refresh storage cleanup issues"
                            location="Admin dashboard → Photo controls → Storage cleanup"
                          />
                        )}
                        {storageCleanupMessage && (
                          <p
                            className="workflow-message"
                            role="status"
                            aria-live="polite"
                          >
                            {storageCleanupMessage}
                          </p>
                        )}
                        {storageCleanupIssues.length ? (
                          <div className="storage-cleanup-list">
                            {storageCleanupIssues.map((issue) => (
                              <div
                                className="storage-cleanup-item"
                                key={issue.id}
                              >
                                <div>
                                  <strong>{issue.fileName}</strong>
                                  <small>
                                    Storage item: {issue.storageKey}
                                  </small>
                                  <small>
                                    Reported{" "}
                                    {new Date(issue.createdAt).toLocaleString()}
                                  </small>
                                  <p>{issue.error}</p>
                                </div>
                                <button
                                  className="position-add"
                                  disabled={storageCleanupBusyId === issue.id}
                                  onClick={() =>
                                    void retryStorageCleanup(issue)
                                  }
                                >
                                  {storageCleanupBusyId === issue.id
                                    ? "Retrying…"
                                    : "Retry cleanup"}
                                </button>
                              </div>
                            ))}
                          </div>
                        ) : (
                          <p className="upload-footnote">
                            When an upload fails after a file was saved, the app
                            records any file it could not remove here. Retry
                            cleanup after storage is available again.
                          </p>
                        )}
                      </div>{" "}
                      {faceSearchEnabled && <div className="face-index-panel">
                        <div className="section-kicker">
                          <Search size={13} /> FACE SEARCH SETUP
                        </div>
                        <h3>Face search preparation</h3>
                        <p className="face-index-help">
                          New uploads are prepared automatically in the
                          background. This button queues any older photos or
                          photos that need a retry. The guest gallery remains
                          available while face search runs.
                        </p>
                        <div
                          className={`face-index-summary ${faceIndexStatus?.facesFound ? "is-ready" : ""}`}
                          role="status"
                          aria-live="polite"
                        >
                          <strong>
                            {faceIndexStatus?.running
                              ? "Indexing now"
                              : faceIndexStatus?.facesFound
                                ? "Face search is ready"
                                : indexingFinishedWithoutFaces
                                  ? "No clear faces detected"
                                  : "Not prepared yet"}
                          </strong>
                          <span>
                            {faceIndexStatus?.running
                              ? `Processed ${faceIndexStatus.processedPhotos} of ${faceIndexStatus.totalPhotos} photos · ${faceIndexStatus.failedPhotos} failed`
                              : faceIndexStatus?.facesFound
                                ? `${faceIndexStatus.facesFound} faces found across ${faceIndexStatus.photosWithFaces} photos (${faceIndexStatus.totalPhotos} uploaded)`
                                : indexingFinishedWithoutFaces
                                  ? `Scanned ${faceIndexStatus?.totalPhotos ?? 0} photos but found no clear faces. Try photos with larger, well-lit faces.`
                                  : `${faceIndexStatus?.totalPhotos ?? 0} photos are being prepared or need preparation`}
                          </span>
                        </div>
                        {faceIndexBusy && (
                          <div
                            className="face-progress-track"
                            aria-label="Photo indexing in progress"
                          >
                            <span />
                          </div>
                        )}
                        {faceIndexMessage && (
                          <p className="face-index-message" role="status">
                            {faceIndexMessage}
                          </p>
                        )}
                        {faceIndexError && (
                          <ErrorNotice
                            message={faceIndexError}
                            action="Prepare face search"
                            location="Admin dashboard → Photo controls → Face Search Setup"
                          />
                        )}
                        {faceIndexStatus?.lastError && (
                          <ErrorNotice
                            message={faceIndexStatus.lastError}
                            action="Prepare face search"
                            location="Admin dashboard → Uploads & Search → Face search preparation"
                          />
                        )}
                        <button
                          className="face-index-button"
                          onClick={() => void indexEventFaces()}
                          disabled={
                            faceIndexBusy || !faceIndexStatus?.totalPhotos
                          }
                        >
                          {faceIndexBusy
                            ? "Adding to queue…"
                            : "Retry or prepare photos"}{" "}
                          <Search size={15} />
                        </button>
                        <p className="face-index-next">
                          You can leave this page while the background work
                          continues. When face search is ready, guests can agree
                          to the privacy notice and search.
                        </p>
                      </div>}
                    </section>

                    <section
                      className="admin-dashboard-section"
                      id="admin-team"
                    >
                      <div className="admin-section-heading">
                        <span>05 · PHOTOGRAPHERS</span>
                        <h3>Team access</h3>
                        <p>
                          Invite photographers and limit uploads to assigned
                          event positions.
                        </p>
                      </div>
                      <div className="invite-section">
                        <div className="position-row">
                          <div>
                            <strong>Invite a Photographer</strong>
                            <span>
                              Share a private link that expires in 24 hours.
                            </span>
                          </div>
                        </div>
                        <form
                          className="invite-form"
                          onSubmit={createPhotographerInvite}
                        >
                          <input
                            type="email"
                            aria-label="Photographer email"
                            placeholder="photographer@example.com"
                            required
                            value={photographerEmail}
                            onChange={(e) =>
                              setPhotographerEmail(e.target.value)
                            }
                          />
                          <button
                            className="position-add"
                            type="submit"
                            disabled={inviteBusy}
                          >
                            {inviteBusy ? "Creating…" : "Create invite"}{" "}
                            <ArrowRight size={14} />
                          </button>
                        </form>
                        {inviteError &&
                          (/copied\./i.test(inviteError) ? (
                            <p className="workflow-message" role="status">
                              {inviteError}
                            </p>
                          ) : (
                            <ErrorNotice
                              message={inviteError}
                              action="Create photographer invitation"
                              location="Admin dashboard → Photographers → Invite a Photographer"
                            />
                          ))}
                        {photographerInviteUrl && (
                          <div className="invite-link-box">
                            <label className="field-label">
                              Copy this invite link
                              <input
                                readOnly
                                value={photographerInviteUrl}
                                onFocus={(e) => e.currentTarget.select()}
                              />
                            </label>
                            <button
                              className="position-add"
                              onClick={() =>
                                void navigator.clipboard
                                  .writeText(photographerInviteUrl)
                                  .then(() =>
                                    setInviteError("Invite link copied."),
                                  )
                                  .catch(() =>
                                    setInviteError(
                                      "Select and copy the invite link above.",
                                    ),
                                  )
                              }
                            >
                              <Copy size={14} /> Copy link
                            </button>
                            <span className="upload-footnote">
                              This link can be used once and expires after 24
                              hours.
                            </span>
                          </div>
                        )}
                      </div>
                      <div className="invite-section">
                        <div className="position-row">
                          <div>
                            <strong>Position assignments</strong>
                            <span>
                              Photographers can upload only to positions
                              assigned here.
                            </span>
                          </div>
                        </div>
                        {photographerAccounts.length ? (
                          <form
                            className="assignment-form"
                            onSubmit={assignPhotographer}
                          >
                            <label className="field-label">
                              Photographer
                              <select
                                required
                                value={selectedPhotographerId}
                                onChange={(e) =>
                                  setSelectedPhotographerId(e.target.value)
                                }
                              >
                                {photographerAccounts.map((photographer) => (
                                  <option
                                    key={photographer.id}
                                    value={photographer.id}
                                  >
                                    {photographer.email}
                                  </option>
                                ))}
                              </select>
                            </label>
                            <label className="field-label">
                              Position
                              <select
                                required
                                value={selectedAssignmentPositionId}
                                onChange={(e) =>
                                  setSelectedAssignmentPositionId(
                                    e.target.value,
                                  )
                                }
                              >
                                {apiPositions.map((position) => (
                                  <option key={position.id} value={position.id}>
                                    {position.name}
                                  </option>
                                ))}
                              </select>
                            </label>
                            <button
                              className="position-add"
                              type="submit"
                              disabled={assignmentBusy || !apiPositions.length}
                            >
                              {assignmentBusy ? "Saving…" : "Assign position"}{" "}
                              <ArrowRight size={14} />
                            </button>
                          </form>
                        ) : (
                          <p className="upload-footnote">
                            Create and share a Photographer invitation first.
                            They will appear here after setting their password.
                          </p>
                        )}
                        {assignmentError && (
                          <ErrorNotice
                            message={assignmentError}
                            action="Update photographer assignment"
                            location="Admin dashboard → Photographers → Position assignments"
                          />
                        )}
                        {assignmentMessage && (
                          <p className="workflow-message" role="status">
                            {assignmentMessage}
                          </p>
                        )}
                        {photographerAssignments.map((assignment) => (
                          <div className="assignment-item" key={assignment.id}>
                            <span>
                              <strong>{assignment.position}</strong>
                              <small>{assignment.email}</small>
                            </span>
                            <button
                              className="position-add"
                              onClick={() =>
                                void removePhotographerAssignment(assignment.id)
                              }
                              aria-label={`Remove ${assignment.email} from ${assignment.position}`}
                            >
                              <X size={15} /> Remove
                            </button>
                          </div>
                        ))}
                      </div>
                    </section>
                    <section
                      className="admin-dashboard-section admin-dashboard-wide"
                      id="admin-details"
                    >
                      <div className="admin-section-heading">
                        <span>06 · EVENT SETUP</span>
                        <h3>Event details and uploads</h3>
                        <p>
                          Update this event’s details, organize positions, and
                          upload photos.
                        </p>
                      </div>
                      <div className="event-detail-fields">
                        <label className="field-label">
                          Event name
                          <input
                            value={eventName}
                            onChange={(e) => setEventName(e.target.value)}
                          />
                        </label>
                        <label className="field-label">
                          Event date
                          <input
                            type="date"
                            value={eventDate}
                            onChange={(e) => setEventDate(e.target.value)}
                          />
                        </label>
                        <label className="field-label">
                          Location
                          <input
                            value={eventLocation}
                            onChange={(e) => setEventLocation(e.target.value)}
                          />
                        </label>
                      </div>
                      <form
                        className="invite-section event-watermark-settings"
                        onSubmit={(event) => {
                          event.preventDefault();
                          void saveEventWatermarkSettings(false);
                        }}
                      >
                        <div className="admin-section-heading">
                          <span>EVENT BRANDING</span>
                          <h3>Watermark settings</h3>
                          <p>Replace or remove the logo and adjust how it appears on future guest downloads. Gallery previews stay clean.</p>
                        </div>
                        <label className="field-label">
                          Replace watermark logo
                          <input
                            type="file"
                            accept="image/png,image/jpeg"
                            onChange={(event) => setReplacementWatermarkLogo(event.target.files?.[0] ?? null)}
                          />
                          <span>PNG or JPG, up to 2 MB. Transparent PNG is supported.</span>
                        </label>
                        {(replacementWatermarkPreview || eventWatermark.logoUrl) && (
                          <div className="watermark-logo-preview">
                            <img
                              src={replacementWatermarkPreview || `${API_BASE}${eventWatermark.logoUrl}`}
                              alt={replacementWatermarkPreview ? "Replacement watermark preview" : "Current event watermark logo"}
                            />
                            <span>{replacementWatermarkPreview ? "New logo preview" : "Current logo"}</span>
                          </div>
                        )}
                        <div className="event-create-fields">
                          <label className="field-label">
                            Logo size
                            <select value={eventWatermark.watermarkSize} onChange={(event) => setEventWatermark((current) => ({ ...current, watermarkSize: event.target.value }))}>
                              <option value="small">Small · about 12% of the photo</option>
                              <option value="medium">Medium · about 20% of the photo</option>
                              <option value="large">Large · about 28% of the photo</option>
                            </select>
                          </label>
                          <label className="field-label">
                            Logo position
                            <select value={eventWatermark.watermarkPosition} onChange={(event) => setEventWatermark((current) => ({ ...current, watermarkPosition: event.target.value }))}>
                              <option value="bottom-right">Bottom right</option>
                              <option value="bottom-left">Bottom left</option>
                              <option value="top-right">Top right</option>
                              <option value="top-left">Top left</option>
                            </select>
                          </label>
                        </div>
                        <label className="field-label">
                          Download watermark opacity · {eventWatermark.watermarkOpacity}%
                          <input
                            type="range"
                            min="10"
                            max="100"
                            step="5"
                            value={eventWatermark.watermarkOpacity}
                            onChange={(event) => setEventWatermark((current) => ({ ...current, watermarkOpacity: Number(event.target.value) }))}
                          />
                          <span>Lower opacity makes the logo more transparent.</span>
                        </label>
                        <div className="event-watermark-actions">
                          <button className="save-button" type="submit" disabled={watermarkSettingsBusy || !eventId}>
                            {watermarkSettingsBusy ? "Saving watermark settings…" : "Save watermark settings"}
                          </button>
                          {eventWatermark.logoUrl && (
                            <button className="delete-photos-button" type="button" disabled={watermarkSettingsBusy} onClick={() => void saveEventWatermarkSettings(true)}>
                              Remove logo and turn watermark off
                            </button>
                          )}
                        </div>
                        {watermarkSettingsMessage && <p className="workflow-message" role="status">{watermarkSettingsMessage}</p>}
                        {watermarkSettingsError && <ErrorNotice message={watermarkSettingsError} action="Update event watermark settings" location="Admin dashboard → Event setup → Watermark settings" />}
                      </form>
                      <section
                        className="camera-ingestion-panel"
                        aria-labelledby="camera-ingestion-title"
                      >
                        <div className="admin-section-heading">
                          <span>CAMERA WORKFLOW</span>
                          <h3 id="camera-ingestion-title">
                            Automatic camera-folder upload
                          </h3>
                          <p>
                            Camera software copies photos into this folder. The
                            backend uploads each complete JPG or PNG to the
                            selected event and upload position.
                          </p>
                        </div>
                        <p className="camera-folder-path">
                          <strong>Watched folder</strong>
                          <code>
                            {cameraIngestionStatus?.folderPath ??
                              "Loading folder location…"}
                          </code>
                        </p>
                        <p className="upload-footnote">
                          The app checks for new files every few seconds and
                          moves successful uploads to a Processed subfolder.
                          Files it cannot upload go to Failed. Monitoring runs
                          only while the local backend is running.
                        </p>
                        {cameraIngestionStatus?.enabled && (
                          <div className="camera-ingestion-state" role="status">
                            <span className="live-pulse" /> Watching for photos
                            for{" "}
                            {cameraIngestionStatus.eventName ??
                              "the selected event"}{" "}
                            ·{" "}
                            {cameraIngestionStatus.positionName ??
                              "selected position"}{" "}
                            · {cameraIngestionStatus.uploaded} uploaded ·{" "}
                            {cameraIngestionStatus.failed} failed
                            {cameraIngestionStatus.lastFile
                              ? ` · Latest: ${cameraIngestionStatus.lastFile}`
                              : ""}
                          </div>
                        )}
                        {cameraIngestionError && (
                          <ErrorNotice
                            message={cameraIngestionError}
                            action="Set up camera-folder upload"
                            location="Admin dashboard → Event setup → Automatic camera-folder upload"
                          />
                        )}
                        {cameraIngestionStatus?.lastError && (
                          <ErrorNotice
                            message={cameraIngestionStatus.lastError}
                            action="Process camera photo"
                            location={`Camera inbox → ${cameraIngestionStatus.lastFile ?? "latest file"}`}
                          />
                        )}
                        <div className="camera-ingestion-actions">
                          <span>
                            Selected target: {eventName} ·{" "}
                            {newPhotosPosition || "Choose an upload position"}
                            {cameraIngestionStatus?.enabled &&
                            cameraIngestionStatus.eventId !== eventId
                              ? " (monitoring is still using the previously selected target above)"
                              : ""}
                          </span>
                          <button
                            className="position-add"
                            disabled={
                              cameraIngestionBusy ||
                              (!cameraIngestionStatus?.enabled &&
                                (!eventId || !apiPositions.length))
                            }
                            onClick={() =>
                              void setCameraIngestion(
                                !cameraIngestionStatus?.enabled,
                              )
                            }
                          >
                            {cameraIngestionBusy
                              ? "Updating…"
                              : cameraIngestionStatus?.enabled
                                ? "Stop monitoring"
                                : "Start monitoring"}
                          </button>
                        </div>
                      </section>
                      <label className="field-label">
                        Upload to position
                        <select
                          value={newPhotosPosition}
                          onChange={(e) => setNewPhotosPosition(e.target.value)}
                        >
                          {positionNames.slice(1).map((p) => (
                            <option key={p}>{p}</option>
                          ))}
                        </select>
                      </label>
                      <p className="upload-step-hint">
                        Step 1: Choose the position above. Step 2: Select
                        photos. Step 3: Wait for the saved or failed summary
                        here.
                      </p>
                      <button
                        className="upload-drop"
                        disabled={uploadBusy}
                        onClick={() => inputRef.current?.click()}
                      >
                        <span className="upload-icon">
                          <CloudUpload size={21} />
                        </span>
                        <strong>
                          {uploadBusy
                            ? "Uploading photos…"
                            : "Choose photos to upload"}
                        </strong>
                        <span>JPG or PNG · choose multiple files</span>
                        <span className="upload-browse">
                          <ImagePlus size={15} /> Browse files
                        </span>
                      </button>
                      <input
                        ref={inputRef}
                        className="visually-hidden"
                        type="file"
                        accept="image/jpeg,image/png"
                        multiple
                        onChange={uploadFiles}
                      />
                      {uploadMessage &&
                        (/(Upload stopped|Upload failed|No photos were saved|failed \()/i.test(
                          uploadMessage,
                        ) ? (
                          <ErrorNotice
                            message={uploadMessage}
                            action="Upload photos"
                            location={
                              isAdmin
                                ? "Admin dashboard → Event setup → Photo upload"
                                : "Photographer uploads → Photo upload"
                            }
                          />
                        ) : (
                          <p
                            className="workflow-message"
                            role="status"
                            aria-live="polite"
                          >
                            {uploadMessage}
                          </p>
                        ))}
                      <div className="position-row">
                        <div>
                          <strong>Event positions</strong>
                          <span>
                            Photos are organized by the moment’s location.
                          </span>
                        </div>
                        <button
                          className="position-add"
                          onClick={() => void addPosition()}
                        >
                          <ImagePlus size={15} /> Add
                        </button>
                      </div>
                      <input
                        className="position-input"
                        placeholder="Add a position, e.g. Cocktail hour"
                        value={newPosition}
                        onChange={(e) => setNewPosition(e.target.value)}
                        onKeyDown={(e) =>
                          e.key === "Enter" && void addPosition()
                        }
                      />
                      {positionMessage &&
                        (/(could not|failed|error|unable|already exists|enter a position)/i.test(
                          positionMessage,
                        ) ? (
                          <ErrorNotice
                            message={positionMessage}
                            action="Add event position"
                            location="Admin dashboard → Event setup → Event positions"
                          />
                        ) : (
                          <p className="workflow-message" role="status">
                            {positionMessage}
                          </p>
                        ))}
                      <div className="upload-footnote">
                        <span className="preview-tag">
                          {apiReady ? "LOCAL API" : "PREVIEW MODE"}
                        </span>
                        {apiReady
                          ? "Event details, positions, and uploaded originals are saved to local PostgreSQL and disk."
                          : "Start PostgreSQL and the local API to persist event edits and photo uploads."}
                      </div>
                      {eventMessage &&
                        (/(could not|failed|error|unable)/i.test(
                          eventMessage,
                        ) ? (
                          <ErrorNotice
                            message={eventMessage}
                            action="Save event details"
                            location="Admin dashboard → Event setup"
                          />
                        ) : (
                          <p className="workflow-message" role="status">
                            {eventMessage}
                          </p>
                        ))}
                      <button
                        className="save-button"
                        disabled={eventBusy}
                        onClick={() => void saveEvent()}
                      >
                        {eventBusy
                          ? "Saving event details…"
                          : "Save event details"}{" "}
                        <Check size={16} />
                      </button>
                    </section>
                  </div>
                </div>
              </>
            )}
          </section>
        </div>
      )}

      {viewer && (
        <div className="viewer-backdrop" onClick={() => setViewer(null)}>
          <button
            className="viewer-close"
            onClick={() => setViewer(null)}
            aria-label="Close"
          >
            <X size={21} />
          </button>
          <button
            className="viewer-arrow viewer-prev"
            aria-label="Previous photo"
            onClick={(e) => {
              e.stopPropagation();
              const ix = visiblePhotos.findIndex((p) => p.id === viewer.id);
              setViewer(
                visiblePhotos[
                  (ix - 1 + visiblePhotos.length) % visiblePhotos.length
                ],
              );
            }}
          >
            <ArrowLeft size={21} />
          </button>
          <img
            src={viewer.fullSrc ?? viewer.src}
            alt={viewer.name}
            onClick={(e) => e.stopPropagation()}
            onError={(event) => {
              const image = event.currentTarget;
              const step = Number(image.dataset.fallbackStep ?? 0);
              const fallback = step === 0 ? viewer.downloadSrc : undefined;
              image.dataset.fallbackStep = String(step + 1);
              if (fallback && image.src !== fallback) image.src = fallback;
              else image.style.visibility = "hidden";
            }}
          />
          <div className="viewer-caption" onClick={(e) => e.stopPropagation()}>
            <span>
              <strong>{viewer.name}</strong>
              <small>
                {viewer.position} · {viewer.time}
              </small>
            </span>
            <button
              className="viewer-download"
              onClick={() => downloadPhoto(viewer)}
            >
              <Download size={16} /> Download
            </button>
          </div>
          <button
            className="viewer-arrow viewer-next"
            aria-label="Next photo"
            onClick={(e) => {
              e.stopPropagation();
              const ix = visiblePhotos.findIndex((p) => p.id === viewer.id);
              setViewer(visiblePhotos[(ix + 1) % visiblePhotos.length]);
            }}
          >
            <ArrowRight size={21} />
          </button>
        </div>
      )}
    </div>
  );
}
