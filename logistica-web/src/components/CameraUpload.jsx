import React, { useRef, useState, useEffect, useCallback } from 'react';
import { useParams, useNavigate, useLocation } from 'react-router-dom';
import { Camera, RefreshCw, Check, X } from 'lucide-react';
import API_URL from "../api";
import { apiErrorMessage, apiFetch } from '../apiClient';

const CameraUpload = () => {
  const { tripId, type } = useParams();
  const navigate = useNavigate();
  const location = useLocation();
  const fileInputRef = useRef(null);
  const uploadInFlightRef = useRef(false);

  const queryParams = new URLSearchParams(window.location.search);
  const photoId = queryParams.get('photoId');
  const cameraContext = location.state || {};
  const expectedReturnPath = type?.toUpperCase() === 'SALIDA'
    ? `/register-exit/${tripId}`
    : type?.toUpperCase() === 'FRONTERA'
      ? `/register-exit/${tripId}`
    : type?.toUpperCase() === 'LLEGADA'
      ? `/register-arrival/${tripId}`
      : null;
  const adminReturnPath = `/trip-details/${tripId}`;
  const returnTo = [expectedReturnPath, adminReturnPath].includes(cameraContext.returnTo)
    ? cameraContext.returnTo
    : null;
  const evidenceCode = cameraContext.photoRequirementVersion === 2
    ? cameraContext.evidenceCode
    : null;

  // Determinar rol del usuario para controlar galería y GPS
  const sessionUser = JSON.parse(sessionStorage.getItem("user") || "null");
  const isDriver = sessionUser?.role === 'Conductor';

  const videoRef = useRef(null);
  const canvasRef = useRef(null);
  const streamRef = useRef(null);
  const cameraRequestIdRef = useRef(0);
  const isMountedRef = useRef(false);
  const [image, setImage] = useState(null);
  const [uploading, setUploading] = useState(false);
  const [uploadError, setUploadError] = useState(null);
  const [duplicateUpload, setDuplicateUpload] = useState(false);

  const returnToRegistration = (refresh = false) => {
    if (!returnTo) {
      navigate(-1);
      return;
    }

    navigate(returnTo, {
      replace: true,
      state: refresh ? { refreshToken: Date.now() } : null
    });
  };

  const startCamera = useCallback(async () => {
    const requestId = ++cameraRequestIdRef.current;
    try {
      const mediaStream = await navigator.mediaDevices.getUserMedia({
        video: { facingMode: { exact: "environment" } },
        audio: false
      }).catch(() => {
        return navigator.mediaDevices.getUserMedia({ video: true });
      });

      // Si salimos de la pantalla mientras el navegador pedía permiso,
      // detenemos la cámara en cuanto se resuelva la solicitud.
      if (!isMountedRef.current || requestId !== cameraRequestIdRef.current) {
        mediaStream.getTracks().forEach(track => track.stop());
        return;
      }

      streamRef.current = mediaStream;
      if (videoRef.current) {
        videoRef.current.srcObject = mediaStream;
      }
    } catch (err) {
      if (!isMountedRef.current || requestId !== cameraRequestIdRef.current) return;
      console.error("Error al acceder a la cámara:", err);
      alert("No se pudo acceder a la cámara. Verifica los permisos.");
    }
  }, []);

  const stopCamera = useCallback(() => {
    cameraRequestIdRef.current += 1;
    if (streamRef.current) {
      streamRef.current.getTracks().forEach(track => track.stop());
      streamRef.current = null;
    }
    if (videoRef.current) {
      videoRef.current.srcObject = null;
    }
  }, []);

  useEffect(() => {
    isMountedRef.current = true;
    startCamera();

    return () => {
      isMountedRef.current = false;
      stopCamera();
    };
  }, [startCamera, stopCamera]);

  const capturePhoto = () => {
    const video = videoRef.current;
    const canvas = canvasRef.current;
    if (video && canvas) {
      canvas.width = video.videoWidth;
      canvas.height = video.videoHeight;
      canvas.getContext('2d').drawImage(video, 0, 0);
      const dataUrl = canvas.toDataURL('image/jpeg', 0.7);
      setImage(dataUrl);
      stopCamera();
    }
  };

  const openGallery = () => {
    fileInputRef.current?.click();
  };

  const handleGalleryImage = (e) => {
    const file = e.target.files?.[0];
    if (!file) return;
    const reader = new FileReader();
    reader.onload = () => {
      setImage(reader.result);
      stopCamera();
    };
    reader.readAsDataURL(file);
  };

  const uploadPhoto = async () => {
    if (uploadInFlightRef.current) return;
    if (!image || !tripId) {
      setUploadError("No hay una fotografía lista para subir.");
      return;
    }
    if (!photoId && cameraContext.photoRequirementVersion === 2 && !evidenceCode) {
      setUploadError("No se identificó la evidencia requerida. Vuelve al registro y selecciónala nuevamente.");
      return;
    }

    uploadInFlightRef.current = true;
    setUploading(true);
    setUploadError(null);
    setDuplicateUpload(false);

    try {
      const base64ToBlob = (base64) => {
        const arr = base64.split(',');
        const mime = arr[0].match(/:(.*?);/)[1];
        const bstr = atob(arr[1]);
        let n = bstr.length;
        const u8arr = new Uint8Array(n);
        while (n--) u8arr[n] = bstr.charCodeAt(n);
        return new Blob([u8arr], { type: mime });
      };

      let latitude = null;
      let longitude = null;

      // Solo capturar GPS si el usuario es conductor
      if (isDriver) {
        try {
          const position = await new Promise((resolve, reject) => {
            navigator.geolocation.getCurrentPosition(resolve, reject, {
              enableHighAccuracy: true,
              timeout: 10000,
              maximumAge: 0
            });
          });
          latitude = position.coords.latitude;
          longitude = position.coords.longitude;
        } catch (gpsError) {
          console.warn("No se pudo obtener GPS:", gpsError);
        }
      }

      const blob = base64ToBlob(image);
      const formData = new FormData();
      formData.append('file', blob, `trip_${tripId}_${type}.jpeg`);
      formData.append("latitude", latitude ?? "");
      formData.append("longitude", longitude ?? "");
      formData.append("captureDate", new Date().toISOString());

      let finalUrl;
      let method;

      if (photoId) {
        finalUrl = `${API_URL}/api/TripPhotos/update/${photoId}`;
        method = "PUT";
      } else {
        if (evidenceCode) formData.append("evidenceCode", evidenceCode);
        finalUrl = `${API_URL}/api/TripPhotos/${tripId}?type=${(type || "").toUpperCase()}`;
        method = "POST";
      }

      const uploadRes = await apiFetch(finalUrl, { method, body: formData });

      if (uploadRes.ok) {
        returnToRegistration(true);
      } else {
        const text = await uploadRes.text();
        let payload = {};
        try {
          payload = text ? JSON.parse(text) : {};
        } catch {
          payload = { message: text };
        }
        const duplicate = uploadRes.status === 409 && payload.error === "duplicate_evidence";
        setDuplicateUpload(duplicate);
        setUploadError(
          (uploadRes.status === 401 || uploadRes.status === 403
            ? await apiErrorMessage(uploadRes)
            : payload.message) ||
          (duplicate
            ? "Esta evidencia ya fue registrada. Vuelve al registro para actualizar la información."
            : `No se pudo subir la fotografía (HTTP ${uploadRes.status}). Puedes intentarlo nuevamente.`)
        );
      }
    } catch (err) {
      console.error("ERROR REAL:", err);
      setUploadError("No se pudo conectar con el servidor. La fotografía sigue disponible para reintentar.");
    } finally {
      uploadInFlightRef.current = false;
      setUploading(false);
    }
  };

  return (
    <div className="min-h-screen bg-black flex flex-col items-center justify-between p-4 text-white">
      <div className="w-full flex justify-between items-center">
        <button onClick={() => returnToRegistration()} className="p-2" disabled={uploading} aria-label="Volver al registro">
          <X size={28} />
        </button>
        <span className="text-center text-sm font-bold uppercase tracking-widest">
          {cameraContext.evidenceLabel || "Cámara Terranera"}
        </span>
        <div className="w-10"></div>
      </div>

      {uploadError && (
        <div className="w-full max-w-md rounded-xl border border-red-400 bg-red-950 px-4 py-3 text-sm text-red-100" role="alert">
          <p>{uploadError}</p>
          {duplicateUpload && (
            <button
              type="button"
              onClick={() => returnToRegistration(true)}
              className="mt-3 min-h-10 rounded-lg bg-white px-4 py-2 font-bold text-red-900"
            >
              Volver al registro y actualizar
            </button>
          )}
        </div>
      )}

      <div className="relative w-full max-w-md aspect-[3/4] bg-gray-900 rounded-3xl overflow-hidden shadow-2xl border border-gray-800">
        {!image ? (
          <video
            ref={videoRef}
            autoPlay
            playsInline
            className="w-full h-full object-cover"
          />
        ) : (
          <img src={image} className="w-full h-full object-cover" alt="Captura" />
        )}
        {/* Input galería — oculto, solo accesible para operaciones/admin */}
        <input
          ref={fileInputRef}
          type="file"
          accept="image/*"
          onChange={handleGalleryImage}
          hidden
        />
        <canvas ref={canvasRef} className="hidden" />
      </div>

      <div className="w-full max-w-md pb-8 flex justify-center items-center gap-8">
        {!image ? (
          <>
            {/* Botón galería: solo visible para Operaciones/Admin */}
            {!isDriver ? (
              <button
                onClick={openGallery}
                className="w-16 h-16 bg-gray-800 rounded-full flex items-center justify-center text-white active:scale-90 transition-transform"
              >
                🖼
              </button>
            ) : (
              <div className="w-16" />
            )}

            <button
              onClick={capturePhoto}
              className="w-20 h-20 bg-white rounded-full border-8 border-gray-800 flex items-center justify-center active:scale-90 transition-transform"
            >
              <div className="w-12 h-12 bg-white rounded-full border-2 border-black"></div>
            </button>
          </>
        ) : (
          <>
            <button
              onClick={() => {
                setImage(null);
                setUploadError(null);
                setDuplicateUpload(false);
                startCamera();
              }}
              className="w-16 h-16 bg-gray-800 rounded-full flex items-center justify-center text-white active:scale-90 transition-transform"
              disabled={uploading}
            >
              <RefreshCw size={28} />
            </button>

            <button
              onClick={uploadPhoto}
              className={`w-20 h-20 ${uploading ? "bg-gray-600" : "bg-green-500"} rounded-full flex items-center justify-center text-white shadow-lg shadow-green-900/20 active:scale-90 transition-transform`}
              disabled={uploading}
            >
              {uploading ? (
                <div className="animate-spin rounded-full h-8 w-8 border-b-2 border-white"></div>
              ) : (
                <Check size={40} />
              )}
            </button>
          </>
        )}
      </div>
    </div>
  );
};

export default CameraUpload;
