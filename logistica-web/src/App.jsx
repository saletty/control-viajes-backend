import { BrowserRouter, Routes, Route, Navigate } from 'react-router-dom';
import { useAuth } from './context/useAuth';
import LoginScreen from './components/LoginScreen';
import DriverDashboard from './components/DriverDashboard';
import OperationsDashboard from './components/OperationsDashboard';
import CameraUpload from './components/CameraUpload';
import NewTrip from './components/NewTrip';
import RegisterStart from "./components/RegisterStart";
import TripDetails from "./components/TripDetails";
import RegisterArrival from "./components/RegisterArrival";
import EventReport from "./components/EventReport";
import EditTrip from './components/EditTrip';
import ProtectedRoute from './components/ProtectedRoute';

function App() {
  const { user } = useAuth();

  return (
    <BrowserRouter>
      <Routes>
        {/* LOGIN */}
        <Route path="/login" element={<LoginScreen />} />
        
        {/* DASHBOARD SEGÚN ROL */}
        <Route path="/dashboard" element={
          user?.role === 'Conductor' ? <Navigate to="/driver" /> : 
          (user?.role === 'Operaciones' || user?.role === 'Admin') ? <OperationsDashboard user={user} /> : 
          <Navigate to="/login" />
        } />

        <Route path="/driver" element={user?.role === 'Conductor' ? <DriverDashboard /> : <Navigate to="/login" />} />
        
        {/* RUTAS DE DETALLES (Asegúrate que los archivos existan en /components) */}
        <Route path="/trip-details/:id" element={
          <ProtectedRoute allowedRoles={["Conductor", "Operaciones", "Admin"]}><TripDetails /></ProtectedRoute>
        } />
        <Route path="/register-exit/:id" element={
          <ProtectedRoute allowedRoles={["Conductor"]}><RegisterStart /></ProtectedRoute>
        } />
        <Route path="/register-arrival/:id" element={
          <ProtectedRoute allowedRoles={["Conductor"]}><RegisterArrival /></ProtectedRoute>
        } />
        <Route path="/event-report/:id" element={
          <ProtectedRoute allowedRoles={["Conductor"]}><EventReport /></ProtectedRoute>
        } />

        {/* OTROS */}
        <Route path="/new-trip" element={
          <ProtectedRoute allowedRoles={["Operaciones"]}><NewTrip /></ProtectedRoute>
        } />
        <Route path="/camera/:tripId/:type" element={
          <ProtectedRoute allowedRoles={["Conductor", "Operaciones", "Admin"]}><CameraUpload /></ProtectedRoute>
        } />
        <Route path="/edit-trip/:id" element={
          <ProtectedRoute allowedRoles={["Operaciones"]}><EditTrip /></ProtectedRoute>
        } />
        
        
        
        {/* REDIRECCIÓN INICIAL */}
        <Route path="/" element={<Navigate replace to={user ? (user.role === 'Conductor' ? "/driver" : "/dashboard") : "/login"} />} />
        <Route path="*" element={<Navigate replace to={user ? (user.role === 'Conductor' ? "/driver" : "/dashboard") : "/login"} />} />
      </Routes>
    </BrowserRouter>
  );
}

export default App;
