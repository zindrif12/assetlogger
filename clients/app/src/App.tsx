import { BrowserRouter, Navigate, Route, Routes } from "react-router-dom";
import { ScanPage, CapturePage, SyncedPage, QueuePage, LoginPage } from "./pages/field";
import { RegisterPage } from "./pages/register";
import { SchedulesPage } from "./pages/admin/schedules";
import { AdminLayout, DashboardPage, AssetsPage, TagsPage, TemplatesPage } from "./pages/admin/admin";

export default function App() {
  return (
    <BrowserRouter>
      <Routes>
        {/* field: a scanned label opens /t/{token} directly — no app install, no login until the checklist */}
        <Route path="/t/:token" element={<ScanPage />} />
        <Route path="/t/:token/capture" element={<CapturePage />} />
        <Route path="/synced/:id" element={<SyncedPage />} />
        <Route path="/queue" element={<QueuePage />} />
        <Route path="/register" element={<RegisterPage />} />
        <Route path="/login" element={<LoginPage />} />
        {/* manager */}
        <Route path="/admin" element={<AdminLayout />}>
          <Route index element={<DashboardPage />} />
          <Route path="assets" element={<AssetsPage />} />
          <Route path="schedules" element={<SchedulesPage />} />
          <Route path="tags" element={<TagsPage />} />
          <Route path="templates" element={<TemplatesPage />} />
        </Route>
        <Route path="*" element={<Navigate to="/queue" replace />} />
      </Routes>
    </BrowserRouter>
  );
}
