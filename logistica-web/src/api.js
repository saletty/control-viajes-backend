const API_URL = import.meta.env.VITE_API_URL
  || (import.meta.env.DEV ? "http://localhost:5015" : "");

if (!API_URL) {
  throw new Error("VITE_API_URL must be configured for production builds.");
}

export default API_URL;
