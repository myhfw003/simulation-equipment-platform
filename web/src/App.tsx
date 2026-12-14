import { useCallback, useMemo, useState, type FormEvent } from 'react';
import { createApi, currentUser, login, type User } from './api/client';
import { Brand, Loading, useAction, useLoad } from './ui';
import { Publish, Assignments, type Selection } from './Lessons';
import { WiringDesk } from './WiringDesk';

const roles = { Admin: '管理员', Teacher: '教师', Student: '学生' };

// 首屏的线稿只说明温室场景，不冒充实时数据。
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

function Login({ onLogin }: { onLogin: (user: User) => void }) {
  const action = useAction();
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    void action.run(async () => onLogin(await login(String(form.get('userName')).trim(), String(form.get('password')))));
  }
  return <main className="signIn">
    <section className="blueprint">
      <Brand />
      <Greenhouse />
      <div><h2>虚拟设备实验室</h2><p>Modbus TCP　/　MQTT</p></div>
    </section>
    <form className="signForm" onSubmit={submit} method="post">
      <h1>登录工作台</h1>
      <label>用户名<input name="userName" autoComplete="username" autoCapitalize="none" required /></label>
      <label>密码<input name="password" type="password" autoComplete="current-password" required /></label>
      {action.error && <p role="alert">{action.error}</p>}
      <button className="primary" disabled={action.pending}>{action.pending ? '登录中…' : '登录'}</button>
    </form>
  </main>;
}

function Workspace({ user, close }: { user: User; close: () => void }) {
  const [selected, setSelected] = useState<Selection | null>(null);
  const action = useAction();
  const api = useMemo(() => createApi(close), [close]);
  return <>
    <header><div className="frame bar">
      <Brand />
      <div className="person"><span>{user.displayName || user.userName}</span>
        <small>{roles[user.role]}</small>
        <button className="plain" disabled={action.pending}
          onClick={() => action.run(async () => { await api.logout(); close(); })}>退出</button>
      </div>
    </div></header>
    <main className="frame work">
      {action.error && <p role="alert">{action.error}</p>}
      {user.role === 'Student'
        ? selected
          ? <WiringDesk api={api} user={user} selection={selected} back={() => setSelected(null)} />
          : <Assignments api={api} user={user} open={setSelected} />
        : user.role === 'Teacher' || user.role === 'Admin'
          ? <Publish api={api} user={user} />
          : <p role="alert">此账号未分配实验权限。</p>}
    </main>
  </>;
}

export default function App() {
  const session = useLoad(currentUser);
  const [account, setAccount] = useState<User | null>();
  const user = account === undefined ? session.data : account;
  const close = useCallback(() => setAccount(previous => previous === account ? null : previous), [account]);
  if (user === undefined) return <main className="frame work"><Loading {...session} /></main>;
  return user ? <Workspace user={user} close={close} /> : <Login onLogin={setAccount} />;
}
