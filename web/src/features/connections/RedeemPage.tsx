import { useState, type FormEvent } from 'react';
import { Link } from 'react-router';
import { useAuth } from '../../app/auth';
import { Icon } from '../../components/common/Icon';
import { redeemConnectionToken, type ConnectionGrant } from '../../lib/api';

/**
 * 接入设备：凭连接令牌换准入。
 *
 * 不需要登录——令牌本身就是凭证。登记按来源地址生效，
 * 所以要在将来运行 Modbus 程序的那台机器上打开这个页面。
 */
export function RedeemPage() {
  const { user } = useAuth();
  const [token, setToken] = useState('');
  const [grant, setGrant] = useState<ConnectionGrant>();
  const [error, setError] = useState('');
  const [pending, setPending] = useState(false);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!token.trim()) {
      setError('请填写连接令牌。');
      return;
    }

    setError('');
    setPending(true);
    try {
      setGrant(await redeemConnectionToken(token));
    } catch (reason) {
      setGrant(undefined);
      setError(reason instanceof Error ? reason.message : '兑换失败，请稍后重试。');
    } finally {
      setPending(false);
    }
  }

  return <main className="login-screen" style={{ gridTemplateColumns: 'minmax(0, 1fr)' }}>
    <section className="login-card" style={{ maxWidth: 980, margin: '0 auto', borderRight: 'none' }}>
      <div className="login-brand">
        <span className="brand-mark lg"><Icon name="plug" /></span>
        <div>
          <div className="brand-name">接入设备</div>
          <div className="brand-sub">凭连接令牌换准入</div>
        </div>
        {user && <Link className="btn ghost sm" to="/" style={{ marginLeft: 'auto' }}>
          <Icon name="left" /><span>返回工作台</span>
        </Link>}
      </div>

      <p className="login-tag">
        填一次连接令牌，服务端就记住这台机器：这台机器之后可以直接连这台设备，
        用什么 Modbus 工具都行。要在将来运行程序的那台机器上填，换了机器得再填一次。
      </p>

      <form className="login-form" onSubmit={submit}>
        <label className="field">
          <span className="label">连接令牌</span>
          <input className="input mono" value={token} aria-label="连接令牌"
            placeholder="例如 7KQF3M2X9W4TB6YD" autoCapitalize="characters" autoComplete="off"
            onChange={event => setToken(event.target.value)} />
        </label>
        {error && <div className="err-text" role="alert">{error}</div>}
        <button className="btn primary lg wide" type="submit" disabled={pending}>
          {pending ? '兑换中…' : '兑换并接入'}
        </button>
      </form>

      {grant && <>
        <div className="creds" style={{ marginTop: 18 }}>
          <div className="cred">
            <div className="cred-k"><span>Modbus TCP 服务器</span><em>站号 1 起，按点表寻址</em></div>
            <div className="cred-v"><span className="secret">{grant.host}:{grant.port}</span></div>
          </div>
          {grant.groups.map(group => <div className="cred" key={group.unitId}>
            <div className="cred-k">
              <span>站号 {group.unitId}</span>
              <em>{group.writable ? '可写' : '只读'}</em>
            </div>
            <div className="cred-v">
              <span className="sub">{group.points.length} 个点位</span>
            </div>
          </div>)}
        </div>

        <section className="panel" style={{ marginTop: 16 }}>
          <div className="panel-head"><h3 className="panel-title">点表</h3></div>
          <div className="table-wrap">
            <table className="data">
              <thead><tr>
                <th>站号</th><th>设备</th><th>点位</th><th>地址</th><th>读写</th>
              </tr></thead>
              <tbody>
                {grant.groups.flatMap(group => group.points.map(point =>
                  <tr key={group.unitId + ':' + point.componentId + ':' + point.tagName}>
                    <td className="mono">{point.unitId}</td>
                    <td className="mono">{point.componentId}</td>
                    <td>{point.displayName}</td>
                    <td className="mono">{point.area} {point.displayAddress}</td>
                    <td>{point.access === 'Write' ? '只写' : point.access === 'Read' ? '只读' : '读写'}</td>
                  </tr>))}
              </tbody>
            </table>
          </div>
        </section>

        <div className="od-stack" style={{ '--od-gap': '14px', marginTop: 16 } as React.CSSProperties}>
          <div>
            <div className="code-head"><span className="label">Python 客户端示例</span></div>
            <pre className="code"><code>{grant.python}</code></pre>
          </div>
          <div>
            <div className="code-head"><span className="label">C# 客户端示例</span></div>
            <pre className="code"><code>{grant.cSharp}</code></pre>
          </div>
        </div>
      </>}
    </section>
  </main>;
}
