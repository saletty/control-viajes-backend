import API_URL from "./api";
import axios from "axios";

const apiOrigin = new URL(API_URL, window.location.origin).origin;
let unauthorizedEventDispatched = false;

const isLoginRequest = (url) =>
  url.pathname.toLowerCase().endsWith("/api/auth/login") ||
  url.pathname.toLowerCase().endsWith("/api/auth/login-driver");

export function resetUnauthorizedNotification() {
  unauthorizedEventDispatched = false;
}

export async function apiFetch(input, init = {}) {
  const inputUrl = input instanceof Request ? input.url : String(input);
  const targetUrl = new URL(inputUrl, API_URL);
  const headers = new Headers(input instanceof Request ? input.headers : undefined);
  new Headers(init.headers).forEach((value, key) => headers.set(key, value));

  // Never forward a bearer token outside the configured API origin.
  headers.delete("Authorization");
  const isApiRequest = targetUrl.origin === apiOrigin;
  const token = isApiRequest && !isLoginRequest(targetUrl)
    ? sessionStorage.getItem("token")
    : null;
  if (token) headers.set("Authorization", `Bearer ${token}`);

  const response = await fetch(input, { ...init, headers });
  if (response.status === 401 && token && !unauthorizedEventDispatched) {
    unauthorizedEventDispatched = true;
    window.dispatchEvent(new Event("api:unauthorized"));
  }
  return response;
}

export const apiAxios = axios.create();

apiAxios.interceptors.request.use((config) => {
  const targetUrl = new URL(config.url || "", config.baseURL || API_URL);
  const headers = config.headers;
  headers.delete?.("Authorization");
  if (targetUrl.origin === apiOrigin && !isLoginRequest(targetUrl)) {
    const token = sessionStorage.getItem("token");
    if (token) headers.set?.("Authorization", `Bearer ${token}`);
  }
  return config;
});

apiAxios.interceptors.response.use(
  (response) => response,
  (error) => {
    const config = error.config;
    const requestUrl = config?.url ? new URL(config.url, config.baseURL || API_URL) : null;
    const hasToken = Boolean(sessionStorage.getItem("token"));
    if (error.response?.status === 401
      && hasToken
      && requestUrl?.origin === apiOrigin
      && !isLoginRequest(requestUrl)
      && !unauthorizedEventDispatched) {
      unauthorizedEventDispatched = true;
      window.dispatchEvent(new Event("api:unauthorized"));
    }
    return Promise.reject(error);
  }
);

export async function apiErrorMessage(response, fallback = "No se pudo completar la solicitud.") {
  if (response?.status === 401) return "La sesión venció. Inicia sesión nuevamente.";
  if (response?.status === 403) return "No tienes permiso para realizar esta acción.";

  try {
    const text = await response.clone().text();
    if (!text) return fallback;
    try {
      const payload = JSON.parse(text);
      if (typeof payload.message === "string") return payload.message;
      if (typeof payload.title === "string") return payload.title;
    } catch {
      // Preserve useful validation and conflict details from the API.
    }
    return text;
  } catch {
    return fallback;
  }
}
