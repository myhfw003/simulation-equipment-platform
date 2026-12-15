import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import { createApi, currentUser, login as loginRequest, type Api, type User } from '../lib/api';

/** 登录态与 API 客户端的共享上下文。401 时统一清登录态，由路由守卫把人送回登录页。 */
interface AuthValue {
  user: User | null;
  api: Api;
  /** 登录态是否还在确认中：确认之前不渲染受保护路由，避免闪一下登录页再闪回工作台。 */
  checking: boolean;
  signIn: (userName: string, password: string) => Promise<void>;
  signOut: () => Promise<void>;
}

const AuthContext = createContext<AuthValue | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  const [user, setUser] = useState<User | null>(null);
  const [checking, setChecking] = useState(true);

  // 会话失效（停用账号、改密、Cookie 过期）时由 API 客户端回调，这里清空登录态。
  const expire = useCallback(() => setUser(null), []);
  const api = useMemo(() => createApi(expire), [expire]);

  useEffect(() => {
    let live = true;
    currentUser().then(
      found => { if (live) { setUser(found); setChecking(false); } },
      () => { if (live) { setUser(null); setChecking(false); } },
    );
    return () => { live = false; };
  }, []);

  const value = useMemo<AuthValue>(() => ({
    user,
    api,
    checking,
    signIn: async (userName, password) => {
      setUser(await loginRequest(userName, password));
    },
    signOut: async () => {
      try {
        await api.logout();
      } finally {
        setUser(null);
      }
    },
  }), [user, api, checking]);

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthValue {
  const value = useContext(AuthContext);
  if (!value) throw new Error('useAuth 必须在 AuthProvider 内使用。');
  return value;
}
