import { NavLink, Outlet, useNavigate } from 'react-router';
import { useAuth } from './auth';
import { Brand } from '../components/common/feedback';

interface MenuItem { to: string; label: string; roles: string[] }

/** 侧边栏只列当前角色可见的模块；路由守卫在后端，这里只是入口。 */
const MENU: MenuItem[] = [
  { to: '/lessons', label: '实验', roles: ['Student', 'Teacher', 'Admin'] },
  { to: '/runs', label: '实例', roles: ['Student', 'Teacher', 'Admin'] },
  { to: '/templates', label: '模板', roles: ['Student', 'Teacher', 'Admin'] },
  { to: '/scenes', label: '场景', roles: ['Student', 'Teacher', 'Admin'] },
  { to: '/my-devices', label: '我的设备', roles: ['Student', 'Teacher', 'Admin'] },
  { to: '/device-library', label: '设备库', roles: ['Teacher', 'Admin'] },
  { to: '/devices', label: '设备目录', roles: ['Student', 'Teacher', 'Admin'] },
  { to: '/class', label: '课堂', roles: ['Teacher', 'Admin'] },
  { to: '/users', label: '账号', roles: ['Admin'] },
  { to: '/audit', label: '审计', roles: ['Admin'] },
];

const ROLE_LABEL: Record<string, string> = {
  Student: '学生', Teacher: '教师', Admin: '管理员',
};

export function ConsoleLayout() {
  const { user, signOut } = useAuth();
  const navigate = useNavigate();
  const items = MENU.filter(item => user && item.roles.includes(user.role));

  return <>
    <header>
      <div className="frame bar">
        <Brand />
        <nav className="menu" aria-label="主导航">
          {items.map(item =>
            <NavLink key={item.to} to={item.to}
              className={({ isActive }) => isActive ? 'menuItem on' : 'menuItem'}>
              {item.label}
            </NavLink>)}
        </nav>
        <div className="person">
          <span>{user?.displayName || user?.userName}</span>
          <small>{user ? ROLE_LABEL[user.role] : ''}</small>
          <button className="plain" type="button" onClick={() => {
            void signOut().then(() => navigate('/login', { replace: true }));
          }}>退出</button>
        </div>
      </div>
    </header>
    <main className="frame work">
      <Outlet />
    </main>
  </>;
}
