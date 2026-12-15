import { useState, type FormEvent } from 'react';
import { Navigate, useNavigate, useSearchParams } from 'react-router';
import { useAuth } from '../../app/auth';
import { Brand } from '../../components/common/feedback';

function Greenhouse() {
  return <svg className="plan" viewBox="0 0 460 225" fill="none" aria-hidden="true">
    <g stroke="currentColor" strokeWidth="1.5" strokeLinejoin="round">
      <path opacity=".3" d="M16 194h428M16 99h428M28 22v186M432 22v186" strokeDasharray="4 5"/>
      <path d="M45 194V98l91-60 92 60 92-60 92 60v96H45ZM228 98v96M45 98h367M136 38v60M320 38v60"/>
      <path d="M60 181h152m31 0h154M91 98v30m90-30v30m169-30v30" />
      {[91,181,350].map(x => <g key={x} transform={'translate(' + x + ' 132)'}>
        <circle r="5" fill="currentColor"/><circle r="11" opacity=".35"/>
      </g>)}
      {[74,119,164,318,363].map(x => <path key={x} transform={'translate(' + x + ' 181)'}
        d="M0 0v-14Q-14-13-14-25Q-1-25 0-14Q1-25 14-25Q14-13 0-14"/> )}
      <circle cx="274" cy="140" r="24"/>
      {[0,90,180,270].map(a => <path key={a} transform={'rotate(' + a + ' 274 140)'}
        d="M274 140q-17-17 0-17q11 0 0 17" />)}
    </g>
  </svg>;
}

export function LoginPage() {
  const { user, signIn } = useAuth();
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const [error, setError] = useState('');
  const [pending, setPending] = useState(false);

  if (user) return <Navigate to={params.get('redirect') || '/'} replace />;

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    setError('');
    setPending(true);
    void signIn(String(form.get('userName')).trim(), String(form.get('password')))
      .then(() => navigate(params.get('redirect') || '/', { replace: true }))
      .catch((reason: unknown) => {
        setError(reason instanceof Error ? reason.message : '登录失败，请稍后重试。');
      })
      .finally(() => setPending(false));
  }

  return <main className="signIn">
    <section className="blueprint">
      <Brand />
      <Greenhouse />
      <h2>虚拟设备实验室</h2>
      <p>Modbus TCP　/　MQTT</p>
    </section>
    <form className="signForm" onSubmit={submit}>
      <h1>登录工作台</h1>
      <label>用户名<input name="userName" autoComplete="username" autoCapitalize="none" required /></label>
      <label>密码<input name="password" type="password" autoComplete="current-password" required /></label>
      {error && <p role="alert">{error}</p>}
      <button className="primary" disabled={pending}>{pending ? '登录中…' : '登录'}</button>
      <p className="muted">账号由管理员批量导入，没有自助注册。</p>
    </form>
  </main>;
}
