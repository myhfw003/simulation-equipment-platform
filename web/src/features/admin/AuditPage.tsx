import { useState } from 'react';
import { useAuth } from '../../app/auth';
import { Loading, useAction, useLoad } from '../../components/common/feedback';

const time = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'short', timeStyle: 'medium' });

const PAGE_SIZES = [20, 50, 100];

/** datetime-local 的值转成 ISO 时间。空值表示不限。 */
function toIso(value: string) {
  if (!value) return undefined;
  const parsed = new Date(value);
  return Number.isNaN(parsed.getTime()) ? undefined : parsed.toISOString();
}

/**
 * 审计日志：按动作、操作者与时间范围过滤，并分页。
 * 记录里不出现 MQTT 凭据与接线单口令。
 */
export function AuditPage() {
  const { api, user } = useAuth();
  const action = useAction();
  const [action_, setActionFilter] = useState('');
  const [actor, setActor] = useState('');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [limit, setLimit] = useState(50);
  const [offset, setOffset] = useState(0);
  const [applied, setApplied] = useState({ action: '', actor: '', from: '', to: '' });

  const page = useLoad(() => api.audit({
    action: applied.action || undefined,
    actor: applied.actor || undefined,
    from: toIso(applied.from),
    to: toIso(applied.to),
    limit,
    offset,
  }));

  if (!user) return null;
  if (user.role !== 'Admin') {
    return <div className="feedback" role="alert">审计日志只对管理员开放。</div>;
  }

  // useLoad 只认版本号：条件变了要显式重新取数，否则表格还是上一次的。
  function filter() {
    setOffset(0);
    setApplied({ action: action_.trim(), actor: actor.trim(), from, to });
    page.reload();
  }

  function reset() {
    setActionFilter('');
    setActor('');
    setFrom('');
    setTo('');
    setOffset(0);
    setApplied({ action: '', actor: '', from: '', to: '' });
    page.reload();
  }

  const data = page.data;
  const total = data?.total ?? 0;
  const shown = data?.items.length ?? 0;

  return <section>
    <div className="sectionTitle">
      <h1>审计日志</h1>
      <button className="plain" onClick={page.reload}>刷新</button>
    </div>
    {action.error && <p role="alert">{action.error}</p>}

    <div className="panel">
      <div className="paramGrid">
        <label>动作
          <input value={action_} onChange={event => setActionFilter(event.target.value)}
            placeholder="例：run（匹配 run.pause 等）" aria-label="动作" />
        </label>
        <label>操作者
          <input value={actor} onChange={event => setActor(event.target.value)}
            placeholder="登录名" aria-label="操作者" />
        </label>
        <label>从
          <input type="datetime-local" value={from} onChange={event => setFrom(event.target.value)}
            aria-label="起始时间" />
        </label>
        <label>到
          <input type="datetime-local" value={to} onChange={event => setTo(event.target.value)}
            aria-label="结束时间" />
        </label>
        <label>每页
          <select value={String(limit)} onChange={event => {
            setLimit(Number(event.target.value));
            setOffset(0);
            page.reload();
          }} aria-label="每页条数">
            {PAGE_SIZES.map(size => <option key={size} value={size}>{size} 条</option>)}
          </select>
        </label>
      </div>
      <div className="buttons">
        <button className="primary" onClick={filter}>筛选</button>
        <button className="plain" onClick={reset}>清空条件</button>
      </div>
    </div>

    <div className="panel">
      <div className="sectionTitle"><h2>记录</h2>
        <span className="muted">共 {total} 条，当前 {shown} 条</span>
      </div>
      {!data ? <Loading {...page} /> : total === 0
        ? <p className="empty">没有符合条件的记录。</p>
        : <table className="tags">
          <thead><tr><th>时间</th><th>操作者</th><th>动作</th><th>对象</th><th>说明</th><th>来源</th></tr></thead>
          <tbody>
            {data.items.map(entry => <tr key={entry.occurredAt + entry.action + entry.targetId}>
              <td><time dateTime={entry.occurredAt}>{time.format(new Date(entry.occurredAt))}</time></td>
              <td>{entry.userId || '—'}</td>
              <td><code>{entry.action}</code></td>
              <td>{entry.targetType}{entry.targetId && <small className="muted"> {entry.targetId}</small>}</td>
              <td>{entry.detail || '—'}</td>
              <td><small className="muted">{entry.ipAddress || '—'}</small></td>
            </tr>)}
          </tbody>
        </table>}
      <div className="buttons">
        <button disabled={offset === 0} onClick={() => { setOffset(Math.max(0, offset - limit)); page.reload(); }}>上一页</button>
        <span className="muted">
          {total === 0 ? '0' : offset + 1}–{Math.min(offset + shown, total)} / {total}
        </span>
        <button disabled={offset + shown >= total} onClick={() => { setOffset(offset + limit); page.reload(); }}>下一页</button>
      </div>
    </div>
  </section>;
}
