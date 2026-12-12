import { useEffect, useState } from "react";
import AuthContext from "./authContextValue";
import { resetUnauthorizedNotification } from "../apiClient";

const isJwtShape = (token) =>
  typeof token === "string" && token.split(".").length === 3;

function clearStoredSession() {
  sessionStorage.removeItem("user");
  sessionStorage.removeItem("token");
}

function readStoredUser() {
  const token = sessionStorage.getItem("token");
  const savedUser = sessionStorage.getItem("user");
  if (!token || !savedUser || !isJwtShape(token)) {
    clearStoredSession();
    return null;
  }

  try {
    const parsed = JSON.parse(savedUser);
    const roles = ["Conductor", "Operaciones", "Admin"];
    if (!Number.isInteger(Number(parsed?.id))
      || !parsed?.name
      || !roles.includes(parsed?.role)
      || parsed?.token !== token) {
      clearStoredSession();
      return null;
    }
    return parsed;
  } catch {
    clearStoredSession();
    return null;
  }
}

export function AuthProvider({ children }) {
  const [user, setUser] = useState(readStoredUser);

  const login = (userData) => {
    if (!isJwtShape(userData?.token) || !Number.isInteger(Number(userData?.id))) {
      throw new Error("El servidor no devolvió una sesión válida. Intenta iniciar sesión nuevamente.");
    }
    resetUnauthorizedNotification();
    setUser(userData);
    sessionStorage.setItem("user", JSON.stringify(userData));
    sessionStorage.setItem("token", userData.token);
  };

  const logout = () => {
    setUser(null);
    clearStoredSession();
    resetUnauthorizedNotification();
  };

  useEffect(() => {
    const handleUnauthorized = () => {
      setUser(null);
      clearStoredSession();
    };
    window.addEventListener("api:unauthorized", handleUnauthorized);
    return () => window.removeEventListener("api:unauthorized", handleUnauthorized);
  }, []);

  return (
    <AuthContext.Provider value={{ user, login, logout, loading: false }}>
      {children}
    </AuthContext.Provider>
  );
}
