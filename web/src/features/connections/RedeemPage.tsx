import { useState, type FormEvent } from 'react';
import { Link } from 'react-router';
import { useAuth } from '../../app/auth';
import { Brand } from '../../components/common/feedback';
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

  return <>
    <header>
      <div className="frame bar">
        <Brand />
        {user && <nav className="menu" aria-label="主导航">
          <Link className="menuItem" to="/">返回工作台</Link>
        </nav>}
      </div>
    </header>
    <main className="frame work">
      <div className="intro">
        <h1>接入设备</h1>
        <p className="muted">
          填一次连接令牌，服务端就记住这台机器：这台机器之后可以直接连这台设备，
          用什么 Modbus 工具都行。要在将来运行程序的那台机器上填，换了机器得再填一次。
        </p>
      </div>
      <form className="panel" onSubmit={submit}>
        <label>连接令牌
          <input value={token} aria-label="连接令牌" placeholder="例如 7KQF3M2X9W4TB6YD"
            autoCapitalize="characters" autoComplete="off"
            onChange={event => setToken(event.target.value)} />
        </label>
        <div className="buttons">
          <button className="primary" disabled={pending}>{pending ? '兑换中…' : '兑换并接入'}</button>
        </div>
        {error && <p role="alert">{error}</p>}
      </form>
      {grant && <div className="panel">
        <h2>{grant.name}</h2>
        <div className="endpoint">
          <span className="muted">Modbus TCP 服务器</span>
          <code>{grant.host}:{grant.port}</code>
        </div>
        <p className="meta">
          {grant.groups.map(group =>
            <span key={group.unitId}>站号 {group.unitId}（{group.writable ? '可写' : '只读'}）</span>)}
        </p>
        <table className="tags">
          <thead><tr><th>站号</th><th>点位</th><th>地址</th><th>读写</th></tr></thead>
          <tbody>
            {grant.groups.flatMap(group => group.points.map(point =>
              <tr key={group.unitId + ':' + point.componentId + ':' + point.tagName}>
                <td className="mono">{point.unitId}</td>
                <td>{point.displayName}</td>
                <td className="mono">{point.area} {point.displayAddress}</td>
                <td>{point.access === 'Write' ? '只写' : point.access === 'Read' ? '只读' : '读写'}</td>
              </tr>))}
          </tbody>
        </table>
        <details className="guide">
          <summary>Python 客户端示例</summary>
          <pre><code>{grant.python}</code></pre>
        </details>
        <details className="guide">
          <summary>C# 客户端示例</summary>
          <pre><code>{grant.cSharp}</code></pre>
        </details>
      </div>}
    </main>
  </>;
}
