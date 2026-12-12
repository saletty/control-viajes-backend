// components/ProtectedRoute.jsx
import { Navigate } from 'react-router-dom';
import { useAuth } from '../context/useAuth';

const ProtectedRoute = ({ children, allowedRoles }) => {
  const { user } = useAuth();

  // Las rutas mejoran la navegación; el backend aplica la autorización efectiva.
  if (!user) {
    return <Navigate to="/login" replace />;
  }

  if (allowedRoles && !allowedRoles.includes(user.role)) {
    return <Navigate to={user.role === "Conductor" ? "/driver" : "/dashboard"} replace />;
  }

  return children;
};

export default ProtectedRoute;
