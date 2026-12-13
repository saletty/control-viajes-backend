import React, { useCallback, useEffect, useRef, useState } from 'react';
import { useLocation, useParams, useNavigate } from 'react-router-dom';
import { ChevronLeft, X, Camera, Trash2, RefreshCw } from 'lucide-react';
import { useAuth } from '../context/useAuth';
import { apiErrorMessage, apiFetch } from '../apiClient';
import API_URL from "../api";
import PhotoInstructionDialog from './PhotoInstructionDialog';
import {
  PHOTO_EVIDENCE_DETAILS,
  V2_EVIDENCE_CODES,
  formatPhotoDateTime,
  getV2RequirementError
} from '../utils/photoEvidence';

const ADUANA_INSTRUCTION = "Capture una fotografía correspondiente al ingreso del camión a Aduana.";

const TripDetails = () => {
  const { id } = useParams();
  const navigate = useNavigate();
  const location = useLocation();
  const { user } = useAuth();
  const isDriver = user?.role === 'Conductor';
  const canDeletePhotos = user?.role === 'Operaciones' || user?.role === 'Admin';

  const [trip, setTrip] = useState(null);
  const [photos, setPhotos] = useState([]);
  const [events, setEvents] = useState([]);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState('');
  const [retryCount, setRetryCount] = useState(0);
  const [modal, setModal] = useState(null);
  const [instruction, setInstruction] = useState(null);
  const [deleteTarget, setDeleteTarget] = useState(null);
  const [deleteError, setDeleteError] = useState('');
  const [deleting, setDeleting] = useState(false);
  const requestSequenceRef = useRef(0);

  const fetchData = useCallback(async () => {
    const requestId = ++requestSequenceRef.current;
    const isCurrentRequest = () => requestId === requestSequenceRef.current;

    setLoading(true);
    setLoadError('');

    try {
      const [tripResponse, photoResponse, eventResponse] = await Promise.all([
        apiFetch(`${API_URL}/api/Trips/${id}`),
        apiFetch(`${API_URL}/api/TripPhotos/${id}`),
        apiFetch(`${API_URL}/api/TripEvents/${id}`)
      ]);

      if (!tripResponse.ok) throw new Error(await apiErrorMessage(tripResponse, 'No se pudo consultar el viaje.'));
      if (!photoResponse.ok) throw new Error(await apiErrorMessage(photoResponse, 'No se pudieron consultar las fotografías.'));
      if (!eventResponse.ok) throw new Error(await apiErrorMessage(eventResponse, 'No se pudieron consultar los eventos.'));

      const [tripData, photoData, eventData] = await Promise.all([
        tripResponse.json(),
        photoResponse.json(),
        eventResponse.json()
      ]);

      if (!tripData || typeof tripData !== 'object') {
        throw new Error('La respuesta del viaje no tiene el formato esperado.');
      }
      if (!Array.isArray(photoData)) throw new Error('La respuesta de fotografías no tiene el formato esperado.');
      if (!Array.isArray(eventData)) throw new Error('La respuesta de eventos no tiene el formato esperado.');
      if (!isCurrentRequest()) return;

      setTrip(tripData);
      setPhotos(photoData);
      setEvents(eventData);
      setLoadError('');
    } catch (error) {
      if (isCurrentRequest()) {
        console.error("Error cargando datos del viaje:", error);
        setLoadError(error.message || 'Error de conexión con el servidor.');
      }
    } finally {
      if (isCurrentRequest()) setLoading(false);
    }
  }, [id]);

  useEffect(() => {
    const requestTimer = window.setTimeout(fetchData, 0);
    return () => {
      window.clearTimeout(requestTimer);
      requestSequenceRef.current += 1;
    };
  }, [fetchData, location.key, retryCount]);

  const confirmDeletePhoto = async () => {
    if (!deleteTarget) return;
    setDeleting(true);
    setDeleteError('');
    try {
      const response = await apiFetch(`${API_URL}/api/TripPhotos/${deleteTarget.id}`, {
        method: 'DELETE'
      });

      if (!response.ok) {
        throw new Error(await apiErrorMessage(response, 'No se pudo eliminar la foto.'));
      }

      setDeleteTarget(null);
      await fetchData();
    } catch (error) {
      setDeleteError(error.message || 'No se pudo eliminar la foto.');
    } finally {
      setDeleting(false);
    }
  };

  const cancelDeletePhoto = () => {
    if (deleting) return;
    setDeleteTarget(null);
    setDeleteError('');
  };

  const openAduanaInstructions = useCallback(() => {
    const evidence = trip?.photoRequirementVersion === 2
      ? PHOTO_EVIDENCE_DETAILS['ADUANA_ENTRY']
      : null;
    setInstruction({
      label: evidence?.label || 'Ingreso a Aduana',
      instruction: evidence?.instruction || ADUANA_INSTRUCTION,
      stageType: 'FRONTERA',
      ...(evidence ? { evidenceCode: 'ADUANA_ENTRY' } : {})
    });
  }, [trip?.photoRequirementVersion]);

  const openEvidenceInstructions = useCallback((stageType, evidenceCode) => {
    const detail = PHOTO_EVIDENCE_DETAILS[evidenceCode];
    if (!detail || detail.type !== stageType) return;
    setInstruction({ ...detail, stageType, evidenceCode });
  }, []);

  const cancelInstruction = useCallback(() => setInstruction(null), []);

  const acceptInstruction = useCallback(() => {
    if (!instruction) return;
    const state = {
      returnTo: `/trip-details/${id}`,
      ...(instruction.evidenceCode ? {
        evidenceCode: instruction.evidenceCode,
        evidenceLabel: instruction.label,
        photoRequirementVersion: 2
      } : {})
    };
    setInstruction(null);
    navigate(`/camera/${id}/${instruction.stageType}`, { state });
  }, [id, instruction, navigate]);

  const openLegacyUpload = useCallback((stageType) => {
    navigate(`/camera/${id}/${stageType}`, {
      state: { returnTo: `/trip-details/${id}` }
    });
  }, [id, navigate]);

  const isV2 = trip?.photoRequirementVersion === 2;
  const isLegacy = trip?.photoRequirementVersion == null || trip?.photoRequirementVersion === 1;
  const unsupportedVersion = trip && !isV2 && !isLegacy;
  const salidaPhotos = photos.filter((photo) => photo.type === 'SALIDA');
  const llegadaPhotos = photos.filter((photo) => photo.type === 'LLEGADA');
  const fronteraPhotos = photos.filter((photo) => photo.type === 'FRONTERA');

  const getStagePresentation = (stageType, stagePhotos) => {
    if (unsupportedVersion) {
      return {
        error: `La versión fotográfica ${trip.photoRequirementVersion} no es compatible con este panel. Reintenta la consulta o solicita revisión.`,
        codes: [],
        photosByCode: new Map(),
        registeredCount: 0
      };
    }
    if (!isV2) {
      return { error: '', codes: [], photosByCode: new Map(), registeredCount: stagePhotos.length };
    }

    const requirementError = getV2RequirementError(trip, stageType);
    if (requirementError) {
      return { error: requirementError, codes: [], photosByCode: new Map(), registeredCount: 0 };
    }

    const evidenceStage = trip.photoEvidence.stages.find((stage) => stage.type === stageType);
    const codes = V2_EVIDENCE_CODES[stageType].filter((code) => evidenceStage.requiredEvidenceCodes.includes(code));
    const photosByCode = new Map();
    for (const code of codes) {
      const matchingPhoto = stagePhotos.find((photo) => photo.type === stageType && photo.evidenceCode === code);
      if (matchingPhoto) photosByCode.set(code, matchingPhoto);
    }

    const summaryCodes = evidenceStage.registeredEvidenceCodes;
    const photoCodesMatchSummary =
      photosByCode.size === summaryCodes.length &&
      summaryCodes.every((code) => photosByCode.has(code));
    if (evidenceStage.photoCount !== stagePhotos.length || !photoCodesMatchSummary) {
      return {
        error: 'El resumen de evidencias no coincide con las fotografías recibidas. Reintenta la consulta antes de continuar.',
        codes: [],
        photosByCode: new Map(),
        registeredCount: 0
      };
    }

    return { error: '', codes, photosByCode, registeredCount: photosByCode.size };
  };

  if (loading) return <div className="p-10 text-center">Cargando...</div>;
  if (loadError) {
    return (
      <div className="min-h-screen bg-gray-50 p-6">
        <section className="mx-auto mt-12 max-w-lg rounded-2xl bg-white p-6 text-center shadow">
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
  if (!trip) return <div className="p-10 text-center">No se encontró el viaje.</div>;

  const salidaPresentation = getStagePresentation('SALIDA', salidaPhotos);
  const fronteraPresentation = getStagePresentation('FRONTERA', fronteraPhotos);
  const llegadaPresentation = getStagePresentation('LLEGADA', llegadaPhotos);
  const eventDateLabel = groupDateLabel(events);

  return (
    <div className="min-h-screen bg-gray-50">
      <header className="bg-white px-6 py-4 flex items-center gap-4 border-b">
        <button type="button" onClick={() => navigate(-1)} aria-label="Volver">
          <ChevronLeft size={24} />
        </button>
        <h1 className="text-xl font-bold">Detalles de Viaje</h1>
      </header>

      <div className="max-w-4xl mx-auto p-4 space-y-6">
        <div className="bg-white rounded-2xl p-6 shadow space-y-1">
          {!isDriver && <p><b>N° Factura:</b> {trip.nro || 'S/N'}</p>}
          <p><b>Chofer:</b> {trip.driverName}</p>
          <p><b>Tracto:</b> {trip.tracto?.placa}</p>
          <p><b>Semiremolque:</b> {trip.semiremolque?.placa}</p>
          <p><b>Ruta:</b> {trip.origin} → {trip.destination}</p>
        </div>

        <PhotoSection
          title="Ingreso a Aduana"
          stageType="FRONTERA"
          photos={fronteraPhotos}
          onClick={(index) => setModal({ photos: fronteraPhotos, index })}
          showUpload={!isDriver}
          onUpload={openAduanaInstructions}
          canDelete={canDeletePhotos}
          onDelete={setDeleteTarget}
          accent="blue"
          photoRequirementVersion={trip.photoRequirementVersion}
          evidence={fronteraPresentation}
          onUploadEvidence={() => openEvidenceInstructions('FRONTERA', 'ADUANA_ENTRY')}
          onRetryRequirements={() => setRetryCount((count) => count + 1)}
        />

        <PhotoSection
          title="Fotos de Parqueo AGESA"
          stageType="SALIDA"
          photos={salidaPhotos}
          onClick={(index) => setModal({ photos: salidaPhotos, index })}
          showUpload={!isDriver && (isLegacy || (isV2 && !salidaPresentation.error))}
          onUpload={() => openLegacyUpload('SALIDA')}
          canDelete={canDeletePhotos}
          onDelete={setDeleteTarget}
          photoRequirementVersion={trip.photoRequirementVersion}
          evidence={salidaPresentation}
          onUploadEvidence={(code) => openEvidenceInstructions('SALIDA', code)}
          onRetryRequirements={() => setRetryCount((count) => count + 1)}
        />

        <PhotoSection
          title="Fotos de Parqueo NOVELIS"
          stageType="LLEGADA"
          photos={llegadaPhotos}
          onClick={(index) => setModal({ photos: llegadaPhotos, index })}
          showUpload={!isDriver && (isLegacy || (isV2 && !llegadaPresentation.error))}
          onUpload={() => openLegacyUpload('LLEGADA')}
          canDelete={canDeletePhotos}
          onDelete={setDeleteTarget}
          photoRequirementVersion={trip.photoRequirementVersion}
          evidence={llegadaPresentation}
          onUploadEvidence={(code) => openEvidenceInstructions('LLEGADA', code)}
          onRetryRequirements={() => setRetryCount((count) => count + 1)}
        />

        {/* Eventos del viaje: mantener su contenido, fechas y evidencias independientes de las fotos por etapa. */}
        <div className="bg-white rounded-2xl p-6 shadow">
          <div className="flex items-baseline gap-3 flex-wrap mb-4">
            <h3 className="font-bold">Eventos del viaje ({events.length})</h3>
            {eventDateLabel && (
              <span className="text-sm font-medium text-gray-500 whitespace-nowrap">{eventDateLabel}</span>
            )}
          </div>

          {events.length === 0 ? (
            <p className="text-gray-400">Sin eventos</p>
          ) : (
            events.map((event) => (
              <div key={event.id} className="mb-6 border rounded-xl p-4 bg-gray-50">
                {event.reason && (
                  <div className="mb-2">
                    <p className="text-xs text-gray-500">Motivo</p>
                    <p className="font-semibold">{event.reason}</p>
                  </div>
                )}

                {event.observation && (
                  <div className="mb-3">
                    <p className="text-xs text-gray-500">Observación</p>
                    <p>{event.observation}</p>
                  </div>
                )}

                {event.photoUrl && (
                  <div className="space-y-2">
                    <img
                      src={event.photoUrl}
                      alt="Evento"
                      onClick={() => setModal({ photos: [{ url: event.photoUrl }], index: 0 })}
                      className="w-full h-56 object-cover rounded-xl cursor-pointer hover:scale-105 transition"
                    />
                    {hasCoordinates(event.latitude, event.longitude) && (
                      <>
                        <p className="text-xs text-gray-500 text-center">
                          {Number(event.latitude).toFixed(6)}, {Number(event.longitude).toFixed(6)}
                        </p>
                        <button
                          type="button"
                          onClick={() => window.open(`https://www.google.com/maps?q=${event.latitude},${event.longitude}`, "_blank", "noopener,noreferrer")}
                          className="w-full bg-blue-600 text-white py-2 rounded-lg text-sm font-bold"
                        >
                          📍 Abrir ubicación del evento
                        </button>
                      </>
                    )}
                  </div>
                )}

                {event.audioUrl && (
                  <audio controls className="w-full">
                    <source src={event.audioUrl} type="audio/webm" />
                    Tu navegador no soporta audio
                  </audio>
                )}

                {formatItemDay(event) && (
                  <p className="text-sm font-medium text-gray-500 mt-2">{formatItemDay(event)}</p>
                )}
              </div>
            ))
          )}
        </div>
      </div>

      {modal && <ImageModal modal={modal} setModal={setModal} />}
      {instruction && (
        <PhotoInstructionDialog
          evidence={instruction}
          onCancel={cancelInstruction}
          onAccept={acceptInstruction}
        />
      )}
      {deleteTarget && (
        <DeletePhotoDialog
          photo={deleteTarget}
          error={deleteError}
          deleting={deleting}
          onCancel={cancelDeletePhoto}
          onConfirm={confirmDeletePhoto}
        />
      )}
    </div>
  );
};

const itemTimestamp = (item) => {
  const raw = item.captureDate || item.createdAt;
  if (!raw) return null;
  const date = new Date(raw);
  return Number.isNaN(date.getTime()) ? null : date;
};

const formatItemDay = (item) => {
  const date = itemTimestamp(item);
  return date ? formatDay(date) : null;
};

const pad = (value) => String(value).padStart(2, "0");
const formatDay = (date) => `${pad(date.getDate())}/${pad(date.getMonth() + 1)}/${date.getFullYear()}`;
const sameDay = (a, b) =>
  a.getFullYear() === b.getFullYear() &&
  a.getMonth() === b.getMonth() &&
  a.getDate() === b.getDate();

const groupDateLabel = (items) => {
  const dates = items.map(itemTimestamp).filter(Boolean).sort((a, b) => a - b);
  if (dates.length === 0) return null;
  const first = dates[0];
  const last = dates[dates.length - 1];
  if (sameDay(first, last)) return formatDay(first);
  return `${formatDay(first)} – ${formatDay(last)}`;
};

const captureDateRange = (photos) => {
  const dates = photos
    .map((photo) => {
      if (!photo.captureDate) return null;
      const date = new Date(photo.captureDate);
      return Number.isNaN(date.getTime()) ? null : date;
    })
    .filter(Boolean)
    .sort((a, b) => a - b);
  if (dates.length === 0) return null;

  const first = formatPhotoDateTime(dates[0].toISOString())?.split(' · ')[0];
  const last = formatPhotoDateTime(dates[dates.length - 1].toISOString())?.split(' · ')[0];
  if (!first || !last) return null;
  return first === last ? first : `${first} – ${last}`;
};

const hasCoordinates = (latitude, longitude) =>
  latitude !== null && latitude !== undefined && longitude !== null && longitude !== undefined &&
  Number.isFinite(Number(latitude)) && Number.isFinite(Number(longitude));

function PhotoMetadata({ photo }) {
  const uploadDate = formatPhotoDateTime(photo.createdAt);
  const captureDate = formatPhotoDateTime(photo.captureDate);

  return (
    <div className="mt-2 space-y-1 text-xs text-gray-500">
      <p>Subida: {uploadDate || 'fecha no disponible'}</p>
      {captureDate && <p>Captura: {captureDate}</p>}
    </div>
  );
}

function PhotoThumbnail({ photo, label, index, onOpen, canDelete, onDelete }) {
  return (
    <article className="min-w-0 rounded-xl border border-gray-100 bg-white p-2">
      <div className="relative">
        <button
          type="button"
          onClick={onOpen}
          aria-label={`Ampliar ${label}`}
          className="block w-full rounded-xl focus:outline-none focus:ring-2 focus:ring-blue-500 focus:ring-offset-2"
        >
          <img
            src={photo.url}
            alt={label}
            className="h-40 w-full rounded-xl object-cover"
          />
        </button>
        {canDelete && (
          <button
            type="button"
            onClick={() => onDelete(photo)}
            aria-label={`Eliminar ${label}`}
            title="Eliminar foto"
            className="absolute right-2 top-2 rounded-lg bg-red-600 p-2 text-white shadow hover:bg-red-700 focus:outline-none focus:ring-2 focus:ring-white"
          >
            <Trash2 size={17} />
          </button>
        )}
      </div>
      <p className="mt-2 break-words text-sm font-semibold text-gray-800">{label || `Foto ${index + 1}`}</p>
      <PhotoMetadata photo={photo} />
    </article>
  );
}

function PhotoSection({
  title,
  stageType,
  photos,
  onClick,
  showUpload,
  onUpload,
  canDelete,
  onDelete,
  accent,
  photoRequirementVersion,
  evidence,
  onUploadEvidence,
  onRetryRequirements
}) {
  const locationPhoto = photos.find((photo) => hasCoordinates(photo.latitude, photo.longitude));
  const dateLabel = captureDateRange(photos);
  const isV2 = photoRequirementVersion === 2;
  const validV2 = isV2 && !evidence?.error && evidence?.codes?.length > 0;
  const usedPhotos = new Set(validV2 ? evidence.photosByCode.values() : []);
  const additionalPhotos = validV2 ? photos.filter((photo) => !usedPhotos.has(photo)) : [];
  const knownCodes = new Set(V2_EVIDENCE_CODES[stageType] || []);
  const headerCount = validV2
    ? `${evidence.registeredCount} / ${evidence.codes.length}`
    : isV2 || evidence?.error
      ? `Fotos almacenadas: ${photos.length}`
      : String(photos.length);
  const titleClass = accent === 'blue' ? 'text-blue-800' : 'text-gray-900';
  const cardClass = accent === 'blue'
    ? 'border-blue-200 bg-blue-50/40'
    : 'border-gray-100 bg-white';

  const photoLabel = (photo, index) => {
    if (isV2 && !validV2) return `Foto ${index + 1}`;
    const detail = PHOTO_EVIDENCE_DETAILS[photo.evidenceCode];
    if (detail?.type === stageType && photo.type === stageType) return detail.label;
    return `Foto ${index + 1}`;
  };

  const renderPhoto = (photo, index, label = photoLabel(photo, index)) => (
    <PhotoThumbnail
      key={photo.id ?? `${photo.url}-${index}`}
      photo={photo}
      label={label}
      index={index}
      onOpen={() => onClick(index)}
      canDelete={canDelete}
      onDelete={onDelete}
    />
  );

  return (
    <section className={`rounded-2xl border p-6 shadow ${cardClass}`}>
      <div className="mb-4 flex flex-wrap items-center justify-between gap-3">
        <div className="flex min-w-0 flex-wrap items-baseline gap-3">
          <h2 className={`font-bold ${titleClass}`}>
            {title} ({headerCount})
          </h2>
          {dateLabel && (
            <span className="whitespace-nowrap text-sm font-medium text-gray-500">
              Rango de capturas: {dateLabel}
            </span>
          )}
        </div>
        {showUpload && (!isV2 || stageType === 'FRONTERA') && (
          <button
            type="button"
            onClick={onUpload}
            className="shrink-0 flex items-center gap-1.5 rounded-xl bg-gray-900 px-4 py-2 text-sm font-semibold text-white transition-all hover:bg-black active:scale-95"
          >
            <Camera size={16} /> Subir foto
          </button>
        )}
      </div>

      {validV2 ? (
        <>
          <div className="grid grid-cols-2 gap-4 md:grid-cols-3">
            {evidence.codes.map((code) => {
              const photo = evidence.photosByCode.get(code);
              const detail = PHOTO_EVIDENCE_DETAILS[code];
              const photoIndex = photo ? photos.indexOf(photo) : -1;
              return photo ? (
                renderPhoto(photo, photoIndex, detail.label)
              ) : (
                <article key={code} className="min-w-0 rounded-xl border border-dashed border-gray-300 bg-gray-50 p-2">
                  <div className="flex h-40 items-center justify-center rounded-xl bg-gray-100 text-sm font-semibold text-gray-400">
                    Pendiente
                  </div>
                  <p className="mt-2 break-words text-sm font-semibold text-gray-800">{detail.label}</p>
                  {showUpload ? (
                    <button
                      type="button"
                      onClick={() => onUploadEvidence(code)}
                      className="mt-2 flex min-h-10 w-full items-center justify-center gap-2 rounded-lg bg-blue-700 px-3 py-2 text-sm font-bold text-white hover:bg-blue-800 focus:outline-none focus:ring-2 focus:ring-blue-500 focus:ring-offset-2"
                    >
                      <Camera size={16} aria-hidden="true" /> Subir evidencia
                    </button>
                  ) : (
                    <p className="mt-2 text-xs font-semibold text-gray-500">Pendiente de registro</p>
                  )}
                </article>
              );
            })}
          </div>

          {additionalPhotos.length > 0 && (
            <div className="mt-6 border-t border-gray-200 pt-4">
              <h3 className="mb-3 text-sm font-bold text-gray-700">Fotografías adicionales o duplicadas</h3>
              <div className="grid grid-cols-2 gap-4 md:grid-cols-3">
                {additionalPhotos.map((photo) => {
                  const index = photos.indexOf(photo);
                  const duplicateCode = knownCodes.has(photo.evidenceCode) && photo.type === stageType;
                  const codeDetail = PHOTO_EVIDENCE_DETAILS[photo.evidenceCode];
                  const label = duplicateCode
                    ? `Evidencia duplicada: ${codeDetail?.label || photo.evidenceCode}`
                    : 'Foto adicional o sin clasificación';
                  return renderPhoto(photo, index, label);
                })}
              </div>
            </div>
          )}
        </>
      ) : (
        <>
          {evidence?.error && (
            <div className="mb-4 rounded-xl border border-amber-200 bg-amber-50 p-4 text-sm text-amber-900">
              <p role="alert" className="font-semibold">{evidence.error}</p>
              <button
                type="button"
                onClick={onRetryRequirements}
                className="mt-3 inline-flex min-h-10 items-center gap-2 rounded-lg bg-amber-800 px-4 py-2 font-bold text-white hover:bg-amber-900"
              >
                <RefreshCw size={16} aria-hidden="true" /> Reintentar consulta
              </button>
            </div>
          )}
          {photos.length === 0 ? (
            <p className="text-gray-400">Sin fotos</p>
          ) : (
            <div className="grid grid-cols-2 gap-4 md:grid-cols-3">
              {photos.map((photo, index) => renderPhoto(photo, index))}
            </div>
          )}
        </>
      )}

      {locationPhoto && (
        <div className="mt-4 space-y-1">
          <p className="text-center text-xs text-gray-500">
            {Number(locationPhoto.latitude).toFixed(6)}, {Number(locationPhoto.longitude).toFixed(6)}
          </p>
          <button
            type="button"
            onClick={() => window.open(`https://www.google.com/maps?q=${locationPhoto.latitude},${locationPhoto.longitude}`, "_blank", "noopener,noreferrer")}
            className="w-full rounded-lg bg-blue-600 py-2 text-sm font-bold text-white"
          >
            📍 Abrir ubicación en Google Maps
          </button>
        </div>
      )}
    </section>
  );
}

const DeletePhotoDialog = ({ photo, error, deleting, onCancel, onConfirm }) => (
  <div className="fixed inset-0 z-[60] flex items-center justify-center bg-black/60 p-4">
    <div className="w-full max-w-md rounded-2xl bg-white p-6 shadow-2xl" role="dialog" aria-modal="true" aria-labelledby="delete-photo-title">
      <div className="flex items-start justify-between gap-4">
        <div>
          <h2 id="delete-photo-title" className="text-lg font-bold text-gray-900">Eliminar esta foto</h2>
          <p className="mt-2 text-sm text-gray-600">
            La foto se eliminará definitivamente del viaje y no se podrá recuperar.
          </p>
        </div>
        <button type="button" onClick={onCancel} disabled={deleting} className="rounded-lg p-1 text-gray-500 hover:bg-gray-100" aria-label="Cerrar">
          <X size={22} />
        </button>
      </div>

      <img src={photo.url} alt="Foto seleccionada para eliminar" className="mt-4 h-36 w-full rounded-xl object-cover" />
      {error && <p role="alert" className="mt-3 text-sm font-medium text-red-600">{error}</p>}

      <div className="mt-5 flex justify-end gap-3">
        <button type="button" onClick={onCancel} disabled={deleting} className="rounded-xl border border-gray-300 px-4 py-2 text-sm font-semibold text-gray-700 hover:bg-gray-50 disabled:opacity-50">
          Cancelar
        </button>
        <button type="button" onClick={onConfirm} disabled={deleting} className="flex items-center gap-2 rounded-xl bg-red-600 px-4 py-2 text-sm font-semibold text-white hover:bg-red-700 disabled:cursor-not-allowed disabled:opacity-50">
          <Trash2 size={16} /> {deleting ? 'Eliminando…' : 'Eliminar foto'}
        </button>
      </div>
    </div>
  </div>
);

const ImageModal = ({ modal, setModal }) => {
  const { photos: modalPhotos, index } = modal;
  const photo = modalPhotos[index];
  if (!photo) return null;

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black p-4" role="dialog" aria-modal="true" aria-label="Fotografía ampliada" onClick={() => setModal(null)}>
      <button type="button" onClick={() => setModal(null)} className="absolute right-5 top-5 text-white" aria-label="Cerrar fotografía">
        <X size={32} />
      </button>
      <img
        src={photo.url}
        alt="Fotografía ampliada"
        className="max-h-[90%] max-w-[90%] object-contain"
        onClick={(event) => event.stopPropagation()}
      />
    </div>
  );
};

export default TripDetails;
