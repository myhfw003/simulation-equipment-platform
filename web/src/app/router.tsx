import type { ReactNode } from 'react';
import { Navigate, createBrowserRouter, useLocation } from 'react-router';
import { useAuth } from './auth';
import { ConsoleLayout } from './layout';
import { LoginPage } from '../features/auth/LoginPage';
import { WorkbenchPage } from '../features/home/WorkbenchPage';
import { LessonsRoute } from '../features/lessons/LessonsPage';
import { RunRoute } from '../features/runs/RunPage';
import { RunsListPage } from '../features/runs/RunsListPage';
import { TemplateEditorRoute, TemplatesPage } from '../features/templates/TemplatesPage';
import { Placeholder } from '../components/common/Placeholder';
import { DevicesPage } from '../features/devices/DevicesPage';
import { DeviceLibraryPage } from '../features/devices/DeviceLibraryPage';
import { MyDevicesPage } from '../features/devices/MyDevicesPage';
import { ScenesPage } from '../features/scenes/ScenesPage';
import { ClassroomPage } from '../features/classroom/ClassroomPage';
import { UsersPage } from '../features/admin/UsersPage';
import { AuditPage } from '../features/admin/AuditPage';

/** 未登录时把人送回登录页，并记住原路径，登录后跳回。 */
function RequireAuth({ children }: { children: ReactNode }) {
  const { user, checking } = useAuth();
  const location = useLocation();
  if (checking) return <p className="muted" role="status">正在确认登录状态…</p>;
  if (!user) {
    const redirect = location.pathname + location.search;
    return <Navigate to={`/login?redirect=${encodeURIComponent(redirect)}`} replace />;
  }
  return children;
}

export const router = createBrowserRouter([
  { path: '/login', element: <LoginPage /> },
  {
    element: <RequireAuth><ConsoleLayout /></RequireAuth>,
    children: [
      { path: '/', element: <WorkbenchPage /> },
      { path: '/lessons', element: <LessonsRoute /> },
      { path: '/runs', element: <RunsListPage /> },
      { path: '/runs/:runId', element: <RunRoute /> },
      { path: '/templates', element: <TemplatesPage /> },
      { path: '/templates/new', element: <TemplateEditorRoute /> },
      { path: '/templates/:templateId', element: <TemplateEditorRoute /> },
      { path: '/devices', element: <DevicesPage /> },
      { path: '/device-library', element: <DeviceLibraryPage /> },
      { path: '/scenes', element: <ScenesPage /> },
      { path: '/my-devices', element: <MyDevicesPage /> },
      { path: '/class', element: <ClassroomPage /> },
      { path: '/users', element: <UsersPage /> },
      { path: '/audit', element: <AuditPage /> },
      { path: '*', element: <Placeholder title="页面不存在"
        plan="这个地址没有对应的页面。" /> },
    ],
  },
]);
