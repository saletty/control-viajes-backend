import React, { useEffect, useState } from 'react';
import { useParams, useNavigate } from 'react-router-dom';
import { ChevronLeft, X, Camera, Trash2 } from 'lucide-react';
import { useAuth } from '../context/AuthContext';
import API_URL from "../api";

const TripDetails = () => {
  const { id } = useParams();
  const navigate = useNavigate();
  const { user } = useAuth();
  const isDriver = user?.role === 'Conductor';

  const [trip, setTrip] = useState(null);
  const [photos, setPhotos] = useState([]);
  const [events, setEvents] = useState([]);
  const [loading, setLoading] = useState(true);
  const [modal, setModal] = useState(null);
  const [deleteTarget, setDeleteTarget] = useState(null);
  const [deleteError, setDeleteError] = useState('');
  const [deleting, setDeleting] = useState(false);
  const canDeletePhotos = user?.role === 'Operaciones' || user?.role === 'Admin';

  const fetchData = async () => {
    try {
      setLoading(true);

      const tripRes = await fetch(`${API_URL}/api/Trips/${id}`);

      if (tripRes.ok) {
        setTrip(await tripRes.json());
      } else {
        const allRes = await fetch(`${API_URL}/api/Trips`);
        const allTrips = await allRes.json();
        setTrip(allTrips.find(t => t.id === parseInt(id)));
      }

      const [photoRes, eventRes] = await Promise.all([
        fetch(`${API_URL}/api/TripPhotos/${id}`),
        fetch(`${API_URL}/api/TripEvents/${id}`)
      ]);

      setPhotos(await photoRes.json());
      setEvents(await eventRes.json());
    } catch (err) {
      console.error("Error cargando datos:", err);
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    fetchData();
  }, [id]);

  const confirmDeletePhoto = async () => {
    if (!deleteTarget) return;
    if (!user?.username) {
      setDeleteError('Cierra sesión e inicia nuevamente para confirmar tu cuenta administrativa.');
      return;
    }

    setDeleting(true);
    setDeleteError('');
    try {
      const response = await fetch(`${API_URL}/api/TripPhotos/${deleteTarget.id}`, {
        method: 'DELETE',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ username: user.username }),
      });

      if (!response.ok) {
        const message = await response.text();
        throw new Error(message || 'No se pudo eliminar la foto.');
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

  const salidaPhotos = photos.filter(p => p.type === "SALIDA");
  const llegadaPhotos = photos.filter(p => p.type === "LLEGADA");
  const fronteraPhotos = photos.filter(p => p.type === "FRONTERA");

  if (loading) return <div className="p-10 text-center">Cargando...</div>;
  if (!trip) return <div className="p-10 text-center">No se encontró el viaje.</div>;

  const eventDateLabel = groupDateLabel(events);

  return (
    <div className="min-h-screen bg-gray-50">

      {/* HEADER */}
      <header className="bg-white px-6 py-4 flex items-center gap-4 border-b">
        <button onClick={() => navigate(-1)}>
          <ChevronLeft size={24} />
        </button>
        <h1 className="text-xl font-bold">Detalles de Viaje</h1>
      </header>

      <div className="max-w-4xl mx-auto p-4 space-y-6">

        {/* INFO */}
        <div className="bg-white rounded-2xl p-6 shadow space-y-1">
          {!isDriver && (
            <p><b>N° Factura:</b> {trip.nro || 'S/N'}</p>
          )}
          <p><b>Chofer:</b> {trip.driverName}</p>
          <p><b>Tracto:</b> {trip.tracto?.placa}</p>
          <p><b>Semiremolque:</b> {trip.semiremolque?.placa}</p>
          <p><b>Ruta:</b> {trip.origin} → {trip.destination}</p>
        </div>

        {/* LLEGADA A FRONTERA */}
        <PhotoSection
          title="Llegada a frontera"
          photos={fronteraPhotos}
          onClick={(index) => setModal({ photos: fronteraPhotos, index })}
          showUpload={!isDriver}
          onUpload={() => navigate(`/camera/${id}/FRONTERA`)}
          canDelete={canDeletePhotos}
          onDelete={setDeleteTarget}
        />

        {/* FOTOS SALIDA */}
        <PhotoSection
          title="Fotos de Salida AGESA"
          photos={salidaPhotos}
          onClick={(index) => setModal({ photos: salidaPhotos, index })}
          showUpload={!isDriver}
          onUpload={() => navigate(`/camera/${id}/SALIDA`)}
          canDelete={canDeletePhotos}
          onDelete={setDeleteTarget}
        />

        {/* FOTOS LLEGADA */}
        <PhotoSection
          title="Fotos de Llegada NOVELIS"
          photos={llegadaPhotos}
          onClick={(index) => setModal({ photos: llegadaPhotos, index })}
          showUpload={!isDriver}
          onUpload={() => navigate(`/camera/${id}/LLEGADA`)}
          canDelete={canDeletePhotos}
          onDelete={setDeleteTarget}
        />

        {/* EVENTOS */}
        <div className="bg-white rounded-2xl p-6 shadow">
          <div className="flex items-baseline gap-3 flex-wrap mb-4">
            <h3 className="font-bold">
              Eventos del viaje ({events.length})
            </h3>
            {eventDateLabel && (
              <span className="text-sm font-medium text-gray-500 whitespace-nowrap">
                {eventDateLabel}
              </span>
            )}
          </div>

          {events.length === 0 ? (
            <p className="text-gray-400">Sin eventos</p>
          ) : (
            events.map((e) => (
              <div key={e.id} className="mb-6 border rounded-xl p-4 bg-gray-50">

                {e.reason && (
                  <div className="mb-2">
                    <p className="text-xs text-gray-500">Motivo</p>
                    <p className="font-semibold">{e.reason}</p>
                  </div>
                )}

                {e.observation && (
                  <div className="mb-3">
                    <p className="text-xs text-gray-500">Observación</p>
                    <p>{e.observation}</p>
                  </div>
                )}

                {e.photoUrl && (
                  <div className="space-y-2">
                    <img
                      src={e.photoUrl}
                      alt="Evento"
                      onClick={() => setModal({ photos: [{ url: e.photoUrl }], index: 0 })}
                      className="w-full h-56 object-cover rounded-xl cursor-pointer hover:scale-105 transition"
                    />
                    {e.latitude && e.longitude && (
                      <>
                        <p className="text-xs text-gray-500 text-center">
                          {e.latitude.toFixed(6)}, {e.longitude.toFixed(6)}
                        </p>
                        <button
                          onClick={() => window.open(`https://www.google.com/maps?q=${e.latitude},${e.longitude}`, "_blank")}
                          className="w-full bg-blue-600 text-white py-2 rounded-lg text-sm font-bold"
                        >
                          📍 Abrir ubicación del evento
                        </button>
                      </>
                    )}
                  </div>
                )}

                {e.audioUrl && (
                  <audio controls className="w-full">
                    <source src={e.audioUrl} type="audio/webm" />
                    Tu navegador no soporta audio
                  </audio>
                )}

                {formatItemDay(e) && (
                  <p className="text-sm font-medium text-gray-500 mt-2">
                    {formatItemDay(e)}
                  </p>
                )}
              </div>
            ))
          )}
        </div>

      </div>

      {modal && <ImageModal modal={modal} setModal={setModal} />}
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

const formatDay = (date) =>
  `${pad(date.getDate())}/${pad(date.getMonth() + 1)}/${date.getFullYear()}`;

const sameDay = (a, b) =>
  a.getFullYear() === b.getFullYear() &&
  a.getMonth() === b.getMonth() &&
  a.getDate() === b.getDate();

const groupDateLabel = (photos) => {
  const dates = photos
    .map(itemTimestamp)
    .filter(Boolean)
    .sort((a, b) => a - b);

  if (dates.length === 0) return null;

  const first = dates[0];
  const last = dates[dates.length - 1];
  if (sameDay(first, last)) return formatDay(first);

  return `${formatDay(first)} – ${formatDay(last)}`;
};

/* GALERÍA */
const PhotoSection = ({ title, photos, onClick, showUpload, onUpload, canDelete, onDelete }) => {
  // Una sola ubicación: la primera foto que tenga coordenadas
  const locationPhoto = photos.find(p => p.latitude && p.longitude);
  const dateLabel = groupDateLabel(photos);

  return (
    <div className="bg-white rounded-2xl p-6 shadow">
      <div className="flex justify-between items-center gap-3 mb-4">
        <div className="flex items-baseline gap-3 flex-wrap min-w-0">
          <h3 className="font-bold">{title} ({photos.length})</h3>
          {dateLabel && (
            <span className="text-sm font-medium text-gray-500 whitespace-nowrap">
              {dateLabel}
            </span>
          )}
        </div>
        {showUpload && (
          <button
            onClick={onUpload}
            className="shrink-0 flex items-center gap-1.5 bg-gray-900 text-white text-sm font-semibold px-4 py-2 rounded-xl hover:bg-black transition-all active:scale-95"
          >
            <Camera size={16} />
            Subir foto
          </button>
        )}
      </div>

      {photos.length === 0 ? (
        <p className="text-gray-400">Sin fotos</p>
      ) : (
        <div className="grid grid-cols-2 md:grid-cols-3 gap-4">
          {photos.map((photo, index) => (
            <div key={photo.id} className="relative group">
              <img
                src={photo.url}
                alt={`${title}, foto ${index + 1}`}
                onClick={() => onClick(index)}
                className="h-40 w-full object-cover rounded-xl cursor-pointer hover:scale-[1.02] transition"
              />
              {canDelete && (
                <button
                  type="button"
                  onClick={() => onDelete(photo)}
                  aria-label="Eliminar foto"
                  title="Eliminar foto"
                  className="absolute top-2 right-2 rounded-lg bg-red-600 p-2 text-white shadow hover:bg-red-700 focus:outline-none focus:ring-2 focus:ring-white"
                >
                  <Trash2 size={17} />
                </button>
              )}
            </div>
          ))}
        </div>
      )}

      {/* Una sola ubicación por sección */}
      {locationPhoto && (
        <div className="mt-4 space-y-1">
          <p className="text-xs text-gray-500 text-center">
            {locationPhoto.latitude.toFixed(6)}, {locationPhoto.longitude.toFixed(6)}
          </p>
          <button
            onClick={() => window.open(`https://www.google.com/maps?q=${locationPhoto.latitude},${locationPhoto.longitude}`, "_blank")}
            className="w-full bg-blue-600 text-white py-2 rounded-lg text-sm font-bold"
          >
            📍 Abrir ubicación en Google Maps
          </button>
        </div>
      )}
    </div>
  );
};

const DeletePhotoDialog = ({ photo, error, deleting, onCancel, onConfirm }) => (
  <div className="fixed inset-0 z-[60] flex items-center justify-center bg-black/60 p-4">
    <div className="w-full max-w-md rounded-2xl bg-white p-6 shadow-2xl">
      <div className="flex items-start justify-between gap-4">
        <div>
          <h2 className="text-lg font-bold text-gray-900">Eliminar esta foto</h2>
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
          <Trash2 size={16} />
          {deleting ? 'Eliminando…' : 'Eliminar foto'}
        </button>
      </div>
    </div>
  </div>
);

/* MODAL */
const ImageModal = ({ modal, setModal }) => {
  const { photos, index } = modal;
  return (
    <div className="fixed inset-0 bg-black flex items-center justify-center z-50">
      <button onClick={() => setModal(null)} className="absolute top-5 right-5 text-white">
        <X size={32} />
      </button>
      <img
        src={photos[index].url}
        className="max-h-[90%] max-w-[90%] object-contain"
      />
    </div>
  );
};

export default TripDetails;
