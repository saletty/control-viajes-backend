import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { useLocation, useNavigate, useParams } from "react-router-dom";
import { Camera, CheckCircle2, ChevronLeft, Loader2, MapPin, RefreshCw } from "lucide-react";
import API_URL from "../api";
import { apiErrorMessage, apiFetch } from '../apiClient';
import PhotoInstructionDialog from "./PhotoInstructionDialog";
import {
  PHOTO_EVIDENCE_DETAILS as EVIDENCE_DETAILS,
  formatPhotoUploadTime as formatUploadTime,
  getV2RequirementError
} from "../utils/photoEvidence";

const LEGACY_PHOTO_COUNT = 3;

const STAGE_DETAILS = {
  FRONTERA: { location: "Aduana", routeType: "FRONTERA" },
  SALIDA: { location: "AGESA", routeType: "salida" },
  LLEGADA: { location: "NOVELIS", routeType: "llegada" }
};

async function readResponse(response) {
  const text = await response.text();
  if (!text) return {};
  try {
    return JSON.parse(text);
  } catch {
    return { message: text };
  }
}

function getMissingEvidenceMessage(missingCodes) {
  const labels = missingCodes.map((code) => EVIDENCE_DETAILS[code]?.label || code);
  if (!labels.length) return "El servidor indicó que faltan evidencias. Actualizamos los datos del viaje.";
  return `Faltan estas fotografías: ${labels.join(", ")}. Actualizamos los datos del viaje.`;
}

function UploadTime({ createdAt }) {
  const time = formatUploadTime(createdAt);
  if (!time) return null;

  return <p className="mt-2 text-center text-xs font-semibold text-slate-500">Subida: {time}</p>;
}

function EvidenceCard({ evidenceCode, photo, onSelect, disabled, isLoading }) {
  const detail = EVIDENCE_DETAILS[evidenceCode];
  return (
    <div className="min-w-0">
      <button
        type="button"
        onClick={onSelect}
        disabled={disabled}
        aria-label={photo ? `Repetir fotografía: ${detail.label}` : `Capturar imagen: ${detail.label}`}
        className={`group relative flex aspect-square w-full min-w-0 flex-col items-center justify-center overflow-hidden rounded-2xl border-2 text-center transition focus:outline-none focus:ring-2 focus:ring-blue-500 focus:ring-offset-2 ${
          photo
            ? "border-emerald-200 bg-emerald-50"
            : "border-dashed border-slate-300 bg-slate-50 hover:border-blue-400 hover:bg-blue-50"
        } ${disabled ? "cursor-not-allowed opacity-70" : ""}`}
      >
        {photo ? (
          <>
            <img src={photo.url} alt={detail.label} className="absolute inset-0 h-full w-full object-cover" />
            <span className="absolute inset-x-0 bottom-0 flex items-center justify-center gap-1 bg-emerald-800/85 px-1 py-2 text-[11px] font-bold text-white sm:text-xs">
              <CheckCircle2 size={15} aria-hidden="true" /> Registrada
            </span>
            {!disabled && (
              <span className="absolute inset-0 flex items-center justify-center bg-black/0 text-sm font-bold text-white opacity-0 transition group-hover:bg-black/35 group-hover:opacity-100 group-focus-visible:bg-black/35 group-focus-visible:opacity-100">
                <span className="rounded-full bg-black/70 px-3 py-2">Repetir fotografía</span>
              </span>
            )}
          </>
        ) : (
          <span className="flex h-full w-full flex-col items-center justify-center gap-2 p-3">
            {isLoading ? (
              <Loader2 className="animate-spin text-blue-600" size={24} aria-hidden="true" />
            ) : (
              <Camera className="text-blue-700" size={25} aria-hidden="true" />
            )}
            <span className="text-sm font-bold leading-snug text-slate-800">{detail.label}</span>
            <span className="text-xs font-bold text-blue-700">Capturar imagen</span>
          </span>
        )}
      </button>
      {photo && <UploadTime createdAt={photo.createdAt} />}
      {!photo && isLoading && (
        <p className="mt-2 text-center text-xs font-semibold text-slate-500">Actualizando…</p>
      )}
    </div>
  );
}

export default function PhotoRegistration({ stageType }) {
  const { id } = useParams();
  const navigate = useNavigate();
  const location = useLocation();

  const [trip, setTrip] = useState(null);
  const [allPhotos, setAllPhotos] = useState([]);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState(null);
  const [retryCount, setRetryCount] = useState(0);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [submitError, setSubmitError] = useState(null);
  const [selectedEvidence, setSelectedEvidence] = useState(null);
  const [refreshingAfterConflict, setRefreshingAfterConflict] = useState(false);
  const loadRequestSequenceRef = useRef(0);

  const loadData = useCallback(async ({ showSpinner = true } = {}) => {
    const requestId = ++loadRequestSequenceRef.current;
    const isCurrentRequest = () => requestId === loadRequestSequenceRef.current;
    if (showSpinner) setLoading(true);
    setLoadError(null);

    try {
      const user = JSON.parse(sessionStorage.getItem("user") || "null");
      if (!user?.name) throw new Error("No se encontró la sesión del conductor.");

      const tripsResponse = await apiFetch(
        `${API_URL}/api/Trips/driver/${encodeURIComponent(user.id)}`
      );
      if (!tripsResponse.ok) throw new Error(await apiErrorMessage(tripsResponse, "No fue posible consultar el viaje asignado."));

      const trips = await tripsResponse.json();
      if (!isCurrentRequest()) return;
      if (!Array.isArray(trips)) throw new Error("La respuesta de viajes no tiene el formato esperado.");

      const selectedTrip = trips.find((item) => Number(item.id) === Number(id));
      if (!selectedTrip) throw new Error("No se encontró el viaje especificado para este conductor.");

      const photosResponse = await apiFetch(`${API_URL}/api/TripPhotos/${id}`);
      if (!photosResponse.ok) throw new Error(await apiErrorMessage(photosResponse, "No fue posible consultar las fotografías del viaje."));
      const tripPhotos = await photosResponse.json();
      if (!isCurrentRequest()) return;
      if (!Array.isArray(tripPhotos)) throw new Error("La respuesta de fotografías no tiene el formato esperado.");

      setTrip(selectedTrip);
      setAllPhotos(tripPhotos);
      setLoadError(null);
    } catch (error) {
      if (isCurrentRequest()) {
        console.error("Error cargando registro fotográfico:", error);
        setLoadError(error.message || "Error de conexión con el servidor.");
      }
    } finally {
      if (isCurrentRequest()) {
        if (showSpinner) setLoading(false);
        setRefreshingAfterConflict(false);
      }
    }
  }, [id, stageType]);

  useEffect(() => {
    const requestTimer = window.setTimeout(() => loadData(), 0);
    return () => {
      window.clearTimeout(requestTimer);
      loadRequestSequenceRef.current += 1;
    };
  }, [loadData, location.key, retryCount]);

  const isV2 = trip?.photoRequirementVersion === 2;
  const isLegacy = trip?.photoRequirementVersion === null || trip?.photoRequirementVersion === 1;
  const hasCustomsEvidence = allPhotos.some((photo) =>
    photo.type === "FRONTERA" && photo.evidenceCode === "ADUANA_ENTRY"
  );
  const activeStageType = isV2 && stageType === "SALIDA" && !hasCustomsEvidence
    ? "FRONTERA"
    : stageType;
  const stage = STAGE_DETAILS[activeStageType];
  const photos = allPhotos.filter((photo) => photo.type === activeStageType);
  let requirementError = null;
  if (trip && trip.photoRequirementVersion !== null && trip.photoRequirementVersion !== 1) {
    requirementError = trip.photoRequirementVersion === 2
      ? getV2RequirementError(trip, activeStageType)
      : "No se pudo identificar la versión de requisitos de este viaje. Reintenta la consulta antes de continuar.";
  }
  const requirementStage = isV2
    ? trip?.photoEvidence?.stages?.find((item) => item.type === activeStageType)
    : null;
  const v2Codes = useMemo(
    () => requirementStage?.requiredEvidenceCodes || [],
    [requirementStage]
  );

  const v2PhotoByCode = useMemo(() => {
    const photosByCode = new Map();
    for (const photo of photos) {
      if (!v2Codes.includes(photo.evidenceCode) || photosByCode.has(photo.evidenceCode)) continue;
      photosByCode.set(photo.evidenceCode, photo);
    }
    return photosByCode;
  }, [photos, v2Codes]);

  const registeredV2Count = v2PhotoByCode.size;
  const legacyComplete = isLegacy && photos.length >= LEGACY_PHOTO_COUNT;
  const v2Complete = isV2 && !requirementError && registeredV2Count === v2Codes.length;
  const canConfirm = (legacyComplete || v2Complete) && !loading && !isSubmitting && !loadError;

  const cancelInstruction = useCallback(() => setSelectedEvidence(null), []);

  const navigateToCamera = useCallback((evidenceCode = null, photo = null) => {
    setSelectedEvidence(null);
    setSubmitError(null);
    const photoQuery = photo?.id ? `?photoId=${encodeURIComponent(photo.id)}` : "";
    const state = {
      returnTo: location.pathname,
      ...(evidenceCode ? {
        evidenceCode,
        evidenceLabel: EVIDENCE_DETAILS[evidenceCode]?.label,
        photoRequirementVersion: 2
      } : {})
    };
    navigate(`/camera/${id}/${stage.routeType}${photoQuery}`, { state });
  }, [id, location.pathname, navigate, stage.routeType]);

  const acceptInstruction = useCallback(() => {
    if (!selectedEvidence) return;
    navigateToCamera(selectedEvidence.code, selectedEvidence.photo);
  }, [navigateToCamera, selectedEvidence]);

  const handleConfirm = async () => {
    if (!canConfirm) return;
    setIsSubmitting(true);
    setSubmitError(null);

    try {
      const endpoint = stageType === "SALIDA" ? "start" : "finish";
      const response = await apiFetch(`${API_URL}/api/Trips/${id}/${endpoint}`, { method: "PUT" });

      if (response.ok) {
        window.alert(
          stageType === "SALIDA"
            ? "Registro exitoso. El viaje ahora está EN RUTA."
            : "Llegada registrada correctamente."
        );
        navigate("/driver");
        return;
      }

      const payload = response.status === 401 || response.status === 403
        ? { message: await apiErrorMessage(response) }
        : await readResponse(response);
      if (response.status === 409 && payload.error === "missing_evidence") {
        setSubmitError(getMissingEvidenceMessage(payload.missingEvidenceCodes || []));
        setRefreshingAfterConflict(true);
        await loadData({ showSpinner: false });
        return;
      }

      setSubmitError(payload.message || payload.error || "No se pudo confirmar el registro. Intenta nuevamente.");
    } catch (error) {
      console.error("Error al confirmar la etapa:", error);
      setSubmitError("No fue posible conectar con el servidor. Verifica la conexión e intenta nuevamente.");
    } finally {
      setIsSubmitting(false);
    }
  };

  if (loading) {
    return (
      <div className="flex min-h-screen items-center justify-center bg-gray-50 px-5">
        <div className="text-center">
          <Loader2 className="mx-auto mb-4 animate-spin text-blue-600" size={40} aria-hidden="true" />
          <p className="font-medium tracking-wide text-gray-500">Sincronizando con Terranera…</p>
        </div>
      </div>
    );
  }

  if (loadError) {
    return (
      <div className="flex min-h-screen items-center justify-center bg-gray-50 px-5">
        <section className="w-full max-w-lg rounded-3xl bg-white p-7 text-center shadow-sm">
          <p role="alert" className="font-semibold text-red-700">{loadError}</p>
          <button
            type="button"
            onClick={() => setRetryCount((count) => count + 1)}
            className="mt-5 inline-flex min-h-11 items-center justify-center gap-2 rounded-xl bg-blue-700 px-5 py-3 font-bold text-white hover:bg-blue-800"
          >
            <RefreshCw size={17} aria-hidden="true" /> Reintentar consulta
          </button>
        </section>
      </div>
    );
  }

  const v2Ready = isV2 && !requirementError;
  const v2Count = requirementStage?.requiredCount || 0;
  const visibleCount = isV2 ? registeredV2Count : photos.length;
  const requiredCount = isV2 ? v2Count : LEGACY_PHOTO_COUNT;

  return (
    <div className="min-h-screen bg-gray-50 pb-12 text-gray-900">
      <header className="sticky top-0 z-10 flex items-center gap-4 border-b border-gray-100 bg-white px-4 py-5 shadow-sm sm:px-6">
        <button
          type="button"
          onClick={() => navigate(-1)}
          aria-label="Volver"
          className="rounded-full p-2 text-gray-600 transition hover:bg-gray-100 focus:outline-none focus:ring-2 focus:ring-blue-500"
        >
          <ChevronLeft size={24} aria-hidden="true" />
        </button>
        <h1 className="text-lg font-bold tracking-tight sm:text-xl">
          {activeStageType === "FRONTERA" ? "Registrar Ingreso a Aduana" : `Registrar Parqueo ${stage.location}`}
        </h1>
      </header>

      <main className="mx-auto mt-2 max-w-2xl space-y-5 px-3 sm:space-y-6 sm:px-4">
        {trip.status === "Rechazado" && stageType === "LLEGADA" && (
          <div className="rounded-r-xl border-l-4 border-red-500 bg-red-50 p-4" role="status">
            <p className="text-sm font-bold text-red-700">Viaje rechazado por Administración</p>
            <p className="mt-1 text-sm text-red-600">Revisa las fotografías del Parqueo NOVELIS y vuelve a confirmar.</p>
          </div>
        )}

        <section className="rounded-[2rem] border border-gray-100 bg-white p-5 shadow-sm sm:p-7" aria-label="Información de la unidad">
          <h2 className="mb-5 text-[10px] font-black uppercase tracking-[0.15em] text-gray-400">Información de Unidad</h2>
          <div className="grid grid-cols-2 gap-x-4 gap-y-6 sm:gap-y-8">
            <div className="min-w-0">
              <p className="mb-1 text-[11px] font-bold uppercase text-gray-400">Tracto</p>
              <p className="break-words text-xl font-extrabold text-gray-900">{trip.tracto?.placa || "---"}</p>
            </div>
            <div className="min-w-0">
              <p className="mb-1 text-[11px] font-bold uppercase text-gray-400">Semirremolque</p>
              <p className="break-words text-xl font-extrabold text-gray-900">{trip.semiremolque?.placa || "---"}</p>
            </div>
            <div className="col-span-2 min-w-0 border-t border-gray-50 pt-4 sm:pt-5">
              <p className="mb-1 text-[11px] font-bold uppercase text-gray-400">Ruta asignada</p>
              <p className="break-words text-lg font-bold leading-tight text-gray-900">
                {trip.origin} <span className="mx-1 text-blue-500" aria-hidden="true">→</span> {trip.destination}
              </p>
            </div>
          </div>
        </section>

        <section className="rounded-[2rem] border border-gray-100 bg-white p-5 shadow-sm sm:p-7" aria-labelledby="evidence-stage-title">
          <div className="mb-5 flex flex-wrap items-center justify-between gap-3">
            <h2 id="evidence-stage-title" className="text-lg font-bold text-gray-900">
              {activeStageType === "FRONTERA" ? "Fotografía de Ingreso a Aduana" : `Fotos de Parqueo ${stage.location}`}
            </h2>
            <span className={`rounded-full px-4 py-1.5 text-xs font-black tracking-tight ${
              canConfirm ? "bg-green-100 text-green-700" : "bg-blue-50 text-blue-700"
            }`} aria-live="polite">
              {visibleCount} / {requiredCount}
            </span>
          </div>

          {v2Ready && (
            <div className="mb-5 flex items-center gap-2 rounded-xl border border-blue-200 bg-blue-50 px-4 py-3 text-sm font-extrabold text-blue-800">
              <MapPin size={19} aria-hidden="true" /> Ubicación: {stage.location}
            </div>
          )}

          {requirementError ? (
            <div className="rounded-2xl border border-amber-200 bg-amber-50 p-4 text-sm text-amber-900">
              <p role="alert" className="font-semibold">{requirementError}</p>
              <button
                type="button"
                onClick={() => setRetryCount((count) => count + 1)}
                className="mt-4 inline-flex min-h-10 items-center gap-2 rounded-lg bg-amber-800 px-4 py-2 font-bold text-white hover:bg-amber-900"
              >
                <RefreshCw size={16} aria-hidden="true" /> Reintentar consulta
              </button>
            </div>
          ) : isV2 ? (
            <div className="grid grid-cols-2 gap-3 sm:gap-4">
              {v2Codes.map((code) => (
                <EvidenceCard
                  key={code}
                  evidenceCode={code}
                  photo={v2PhotoByCode.get(code)}
                  isLoading={refreshingAfterConflict}
                  disabled={isSubmitting || loading}
                  onSelect={() => setSelectedEvidence({
                    code,
                    ...EVIDENCE_DETAILS[code],
                    photo: v2PhotoByCode.get(code) || null
                  })}
                />
              ))}
            </div>
          ) : (
            <>
              <div className="grid grid-cols-3 gap-3">
                {[0, 1, 2].map((index) => {
                  const photo = photos[index];
                  return (
                    <div key={photo?.id || `legacy-${index}`} className="min-w-0">
                      <button
                        type="button"
                        onClick={() => navigateToCamera(null, photo || null)}
                        disabled={isSubmitting}
                        aria-label={photo ? `Repetir fotografía ${index + 1}` : `Capturar foto ${index + 1}`}
                        className="relative flex aspect-square w-full items-center justify-center overflow-hidden rounded-2xl border-2 border-gray-200 bg-gray-50 focus:outline-none focus:ring-2 focus:ring-blue-500 focus:ring-offset-2 disabled:opacity-60"
                      >
                        {photo ? (
                          <>
                            <img src={photo.url} alt={`Fotografía registrada ${index + 1}`} className="absolute inset-0 h-full w-full object-cover" />
                            <span className="absolute inset-x-0 bottom-0 bg-black/65 px-1 py-1.5 text-[10px] font-bold text-white">Toca para repetir</span>
                          </>
                        ) : (
                          <span className="flex flex-col items-center gap-1 p-1 text-center">
                            <Camera className="text-gray-500" size={24} aria-hidden="true" />
                            <span className="text-[10px] font-bold uppercase text-gray-500">Foto {index + 1}</span>
                          </span>
                        )}
                      </button>
                      {photo && <UploadTime createdAt={photo.createdAt} />}
                    </div>
                  );
                })}
              </div>
              <p className="mt-4 text-center text-xs font-bold text-gray-500">
                {photos.length < LEGACY_PHOTO_COUNT ? "Toca un recuadro para capturar" : "Toca una fotografía para repetirla"}
              </p>
            </>
          )}

          {submitError && (
            <p role="alert" className="mt-5 rounded-xl border border-red-200 bg-red-50 p-4 text-sm font-semibold text-red-700">
              {submitError}
            </p>
          )}
        </section>

        {!requirementError && (
          <section className="pt-1">
            <button
              type="button"
              onClick={handleConfirm}
              disabled={!canConfirm}
              className={`flex min-h-14 w-full items-center justify-center gap-3 rounded-[1.2rem] px-4 py-4 text-center text-base font-black shadow-xl transition sm:text-lg ${
                canConfirm
                  ? "bg-[#05050a] text-white shadow-gray-300 active:scale-[0.98]"
                  : "cursor-not-allowed bg-gray-200 text-gray-400 shadow-none"
              }`}
            >
              {isSubmitting ? (
                <><Loader2 className="animate-spin" size={23} aria-hidden="true" /> Procesando…</>
              ) : (
                "Confirmar Registro de Parqueo"
              )}
            </button>
            <p className="mt-4 text-center text-[10px] font-medium uppercase leading-relaxed tracking-widest text-gray-400">
              Terranera SRL - Logística y Transporte Internacional
            </p>
          </section>
        )}
      </main>

      {selectedEvidence && (
        <PhotoInstructionDialog
          evidence={selectedEvidence}
          onCancel={cancelInstruction}
          onAccept={acceptInstruction}
        />
      )}
    </div>
  );
}
