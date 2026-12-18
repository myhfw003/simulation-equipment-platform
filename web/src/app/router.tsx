import type { ReactNode } from 'react';
import { Navigate, createBrowserRouter, useLocation } from 'react-router';
import { useAuth } from './auth';
import { ConsoleLayout } from './layout';
import { LoginPage } from '../features/auth/LoginPage';
import { RedeemPage } from '../features/connections/RedeemPage';
import { WorkbenchPage } from '../features/home/WorkbenchPage';
import { RunRoute } from '../features/runs/RunPage';
import { RunsListPage } from '../features/runs/RunsListPage';
import { Placeholder } from '../components/common/Placeholder';
import { DevicesPage } from '../features/devices/DevicesPage';
import { DeviceLibraryPage } from '../features/devices/DeviceLibraryPage';
import { MyDevicesPage } from '../features/devices/MyDevicesPage';
import { ScenesPage } from '../features/scenes/ScenesPage';
import { SceneEditorRoute } from '../features/scenes/SceneEditor';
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
  // 接入设备：凭连接令牌换准入。不要求登录——令牌本身就是凭证。
  { path: '/connect', element: <RedeemPage /> },
  {
    element: <RequireAuth><ConsoleLayout /></RequireAuth>,
    children: [
      { path: '/', element: <WorkbenchPage /> },
      { path: '/runs', element: <RunsListPage /> },
      { path: '/runs/:runId', element: <RunRoute /> },
      { path: '/devices', element: <DevicesPage /> },
      { path: '/device-library', element: <DeviceLibraryPage /> },
      { path: '/scenes', element: <ScenesPage /> },
      { path: '/scenes/new', element: <SceneEditorRoute /> },
      { path: '/scenes/:id/edit', element: <SceneEditorRoute /> },
      { path: '/my-devices', element: <MyDevicesPage /> },
      { path: '/users', element: <UsersPage /> },
      { path: '/audit', element: <AuditPage /> },
      { path: '*', element: <Placeholder title="页面不存在"
        plan="这个地址没有对应的页面。" /> },
    ],
  },
]);
