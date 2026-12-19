import { useEffect, useState, type FormEvent } from 'react';
import { Navigate, useNavigate, useSearchParams } from 'react-router';
import { useAuth } from '../../app/auth';
import { Icon } from '../../components/common/Icon';
import { demoAccounts, type DemoAccount } from '../../lib/api';

const ROLE_NAMES: Record<DemoAccount['role'], string> = { Student: '学生', Teacher: '教师', Admin: '管理员' };

/**
 * 登录页。左右分栏：左边填账号，右边说明这平台是干什么的。
 *
 * 结构取自控制台原型的 .login-screen。底部「演示账号」仅在服务端配置
 * Demo:Enabled=true 时出现（后端返回清单），点击即用该账号口令登录；
 * 正式上线不配置该开关，这块自动隐藏。
 */
export function LoginPage() {
  const { user, signIn } = useAuth();
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const [error, setError] = useState('');
  const [pending, setPending] = useState(false);
  const [demos, setDemos] = useState<DemoAccount[]>([]);
  const [demoPending, setDemoPending] = useState('');

  useEffect(() => {
    let live = true;
    void demoAccounts().then(list => { if (live) setDemos(list); });
    return () => { live = false; };
  }, []);

  if (user) return <Navigate to={params.get('redirect') || '/'} replace />;

  function signInAs(demo: DemoAccount) {
    setError('');
    setDemoPending(demo.userName);
    void signIn(demo.userName, demo.password)
      .then(() => navigate(params.get('redirect') || '/', { replace: true }))
      .catch((reason: unknown) => {
        setError(reason instanceof Error ? reason.message : '登录失败，请稍后重试。');
      })
      .finally(() => setDemoPending(''));
  }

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

  return <main className="login-screen">
    <section className="login-card">
      <div className="login-brand">
        <span className="brand-mark lg"><Icon name="layers" /></span>
        <div>
          <div className="brand-name">SimYard</div>
          <div className="brand-sub">传感器虚拟仿真平台</div>
        </div>
      </div>
      <p className="login-tag">
        在浏览器里搭建仿真场景、开出虚拟设备实例，实时查看传感器读数与设备状态；
        用你自己的程序通过 Modbus TCP / MQTT 连上来采集与控制。
      </p>
      <form className="login-form" onSubmit={submit} autoComplete="off" noValidate>
        <label className="field">
          <span className="label">用户名</span>
          <input className="input" name="userName" type="text" placeholder="例如 stu_lin"
            autoCapitalize="off" spellCheck={false} autoComplete="username" required />
        </label>
        <label className="field">
          <span className="label">密码</span>
          <input className="input" name="password" type="password" placeholder="请输入密码"
            autoComplete="current-password" required />
        </label>
        {error && <div className="err-text" role="alert">{error}</div>}
        <button className="btn primary lg wide" type="submit" disabled={pending}>
          {pending ? '登录中…' : '登录控制台'}
        </button>
      </form>
      {demos.length > 0 ? <div className="demo-accounts">
        <div className="demo-title">演示账号 · 点击直接登录</div>
        <div className="demo-list">
          {demos.map(demo => <button
            key={demo.userName}
            type="button"
            className="demo-account"
            disabled={pending || demoPending !== ''}
            onClick={() => signInAs(demo)}
          >
            <span className="avatar sm">{demo.displayName.slice(0, 1)}</span>
            <span className="demo-meta">
              <b>{demo.displayName}</b>
              <span>{ROLE_NAMES[demo.role]} · {demo.userName}{demoPending === demo.userName ? ' · 登录中…' : ''}</span>
            </span>
          </button>)}
        </div>
        <div className="login-foot">仅开发环境显示（Demo:Enabled=true）；正式上线请移除该配置。</div>
      </div> : <div className="demo-accounts">
        <div className="demo-title">账号从哪来</div>
        <div className="login-foot">
          账号由管理员统一导入，不提供注册入口。首次部署生成的账号是
          <span className="mono"> admin</span>，初始口令在服务第一次启动时由部署者设定；
          其余账号由管理员在「账号管理」里新建或批量导入。账号问题请联系管理员。
        </div>
      </div>}
    </section>
    <aside className="login-side" aria-hidden="true">
      <div className="side-grid" />
      <div className="side-copy">
        <div className="side-kicker mono">PROCESS SIMULATION · MODBUS TCP · MQTT</div>
        <div className="side-title">建场景，开实例，<br />用自己的程序连上来。</div>
        <div className="side-rows">
          <div><b className="mono">0.1 s</b><span>过程模型步长 · 场景可调</span></div>
          <div><b className="mono">1502–1699</b><span>每个实例独占一个 Modbus 端口</span></div>
          <div><b className="mono">0.2 s</b><span>遥测最小间隔 · 变化触发</span></div>
        </div>
      </div>
    </aside>
  </main>;
}
