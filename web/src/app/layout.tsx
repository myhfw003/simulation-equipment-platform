import { useEffect, useState } from 'react';
import { NavLink, Outlet, useLocation, useNavigate } from 'react-router';
import { useAuth } from './auth';
import { Icon } from '../components/common/Icon';

interface MenuItem { to: string; label: string; icon: string; roles: string[]; end?: boolean }

const ALL = ['Student', 'Teacher', 'Admin'];

/** 侧边栏只列当前角色可见的模块；路由守卫在后端，这里只是入口。 */
const MENU: MenuItem[] = [
  { to: '/', label: '工作台', icon: 'home', roles: ALL, end: true },
  { to: '/scenes', label: '场景库', icon: 'layers', roles: ALL },
  { to: '/runs', label: '运行实例', icon: 'play', roles: ALL },
  { to: '/my-devices', label: '我的设备', icon: 'chip', roles: ALL },
  { to: '/device-library', label: '设备库', icon: 'database', roles: ['Teacher', 'Admin'] },
  { to: '/devices', label: '设备目录', icon: 'book', roles: ALL },
  { to: '/users', label: '账号管理', icon: 'users', roles: ['Admin'] },
  { to: '/audit', label: '审计日志', icon: 'file', roles: ['Admin'] },
];

const ROLE_LABEL: Record<string, string> = {
  Student: '学生', Teacher: '教师', Admin: '管理员',
};

/** 顶栏标题：按路径认。认不出就用「工作台」。 */
function titleOf(pathname: string): string {
  if (pathname === '/') return '工作台';
  if (pathname.startsWith('/scenes/new')) return '新建场景';
  if (/^\/scenes\/\d+\/edit$/.test(pathname)) return '编辑场景';
  if (pathname.startsWith('/scenes')) return '场景库';
  if (/^\/runs\/[^/]+$/.test(pathname)) return '实例详情';
  if (pathname.startsWith('/runs')) return '运行实例';
  if (pathname.startsWith('/my-devices')) return '我的设备';
  if (pathname.startsWith('/device-library')) return '设备库';
  if (pathname.startsWith('/devices')) return '设备目录';
  if (pathname.startsWith('/users')) return '账号管理';
  if (pathname.startsWith('/audit')) return '审计日志';
  return '工作台';
}

/** 控制台外壳：左侧导航 + 顶栏。结构取自控制台原型的 .shell。 */
export function ConsoleLayout() {
  const { user, signOut } = useAuth();
  const navigate = useNavigate();
  const location = useLocation();
  const [collapsed, setCollapsed] = useState(
    () => localStorage.getItem('simyard.nav') === '1');
  const items = MENU.filter(item => user && item.roles.includes(user.role));

  // 折叠状态记在本机：投影演示时收起导航，屏幕小一点也收。
  useEffect(() => {
    localStorage.setItem('simyard.nav', collapsed ? '1' : '0');
  }, [collapsed]);

  return <div className={'shell' + (collapsed ? ' nav-collapsed' : '')}>
    <aside className="sidebar">
      <div className="sidebar-brand">
        <span className="brand-mark"><Icon name="layers" /></span>
        <div className="brand-text">
          <b>SimYard</b>
          <span>传感器虚拟仿真</span>
        </div>
      </div>
      <nav className="sidenav" aria-label="主导航">
        {items.map(item => <NavLink key={item.to} to={item.to} end={item.end}
          className={({ isActive }) => 'nav-item' + (isActive ? ' active' : '')}
          title={item.label}>
          <Icon name={item.icon} />
          <span>{item.label}</span>
        </NavLink>)}
      </nav>
      <div className="sidebar-foot">
        <div className="foot-note">虚拟设备仿真平台 · 教学与培训</div>
      </div>
    </aside>
    <div className="main">
      <header className="topbar">
        <button className="btn icon ghost nav-toggle" type="button"
          aria-label={collapsed ? '展开导航' : '折叠导航'} aria-expanded={!collapsed}
          onClick={() => setCollapsed(!collapsed)}>
          <Icon name="menu" />
        </button>
        <div className="topbar-title">
          <h1 className="top-h">{titleOf(location.pathname)}</h1>
        </div>
        <div className="topbar-right">
          <span className="user-chip">
            <span className="avatar">{(user?.displayName || user?.userName || '?').slice(0, 1)}</span>
            <span className="user-meta">
              <b>{user?.displayName || user?.userName}</b>
              <span>{user ? ROLE_LABEL[user.role] : ''} · {user?.userName}</span>
            </span>
          </span>
          <button className="btn ghost sm" type="button" onClick={() => {
            void signOut().then(() => navigate('/login', { replace: true }));
          }}>
            <Icon name="logout" />
            <span>退出</span>
          </button>
        </div>
      </header>
      <div className="content">
        <div className="view">
          <Outlet />
        </div>
      </div>
    </div>
  </div>;
}
