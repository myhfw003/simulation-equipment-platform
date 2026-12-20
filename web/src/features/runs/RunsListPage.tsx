import { useMemo, useState } from 'react';
import { Link } from 'react-router';
import { useAuth } from '../../app/auth';
import { useLoad } from '../../components/common/feedback';
import { Icon } from '../../components/common/Icon';
import type { Run } from '../../lib/api';

const time = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'medium', timeStyle: 'short' });
const PAGE_SIZE = 50;

/** 实例状态的徽标。 */
function stateBadge(run: Run) {
  if (run.state === 'Running') return <span className="badge ok"><i className="dot" />运行中</span>;
  if (run.state === 'Paused') return <span className="badge warn"><i className="dot" />已暂停</span>;
  if (run.state === 'Stopped') return <span className="badge muted"><i className="dot" />已停止</span>;
  return <span className="badge signal"><i className="dot" />{run.state}</span>;
}

/**
 * 运行实例列表。学生只看自己的；教师与管理员看全部并可按归属筛选（巡视各组状态）。
 * 教师可以打开学生的控制台看点位、注入故障；接线单与凭据不随查看权开放。
 * 列表分页加载；勾选多个实例后可批量激活、批量停止、导出连接信息（CSV）。
 */
export function RunsListPage() {
  const { api, user } = useAuth();
  const [owner, setOwner] = useState('');
  const [status, setStatus] = useState('');
  const [skip, setSkip] = useState(0);
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [message, setMessage] = useState('');
  const [busy, setBusy] = useState(false);
  const page = useLoad(() => api.runsPage({ owner: owner || undefined, status: status || undefined, skip, take: PAGE_SIZE }));
  // 共享实例：参与者不是归属者，但照样要能进去。
  const instances = useLoad(api.sceneInstances);

  const teacher = user?.role !== 'Student';
  const runs = useMemo(() => page.data?.items ?? [], [page.data]);
  const total = page.data?.total ?? 0;
  const owners = useMemo(() => [...new Set(runs.map(run => run.ownerId))], [runs]);
  const sharedRunIds = useMemo(() => new Set((instances.data ?? []).map(instance => instance.runId)), [instances.data]);

  if (!user) return null;

  const reload = () => { page.reload(); instances.reload(); };

  function toggleOne(id: string) {
    setSelected(previous => {
      const next = new Set(previous);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
  }

  function toggleAll() {
    setSelected(previous => previous.size === runs.length ? new Set() : new Set(runs.map(run => run.id)));
  }

  async function runBatch(action: (ids: string[]) => Promise<string>) {
    const ids = [...selected];
    if (ids.length === 0 || busy) return;
    setBusy(true);
    setMessage('');
    try {
      setMessage(await action(ids));
      setSelected(new Set());
      reload();
    } catch (error) {
      setMessage(error instanceof Error ? error.message : '批量操作失败。');
    } finally {
      setBusy(false);
    }
  }

  const activateSelected = () => runBatch(async ids => {
    const results = await api.batchActivate(ids);
    const failed = results.filter(item => !item.ok);
    return failed.length === 0
      ? `已激活 ${results.length} 个实例。`
      : `已激活 ${results.length - failed.length} 个，失败 ${failed.length} 个：${failed.slice(0, 3).map(item => `${item.runId}（${item.error ?? '失败'}）`).join('；')}`;
  });

  const stopSelected = () => runBatch(async ids => {
    const results = await api.batchStop(ids);
    const failed = results.filter(item => !item.ok);
    return failed.length === 0
      ? `已停止 ${results.length} 个实例。`
      : `已停止 ${results.length - failed.length} 个，失败 ${failed.length} 个。`;
  });

  const exportSelected = () => runBatch(async ids => {
    const blob = await api.batchConnectionCsv(ids);
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url;
    link.download = 'connections.csv';
    link.click();
    URL.revokeObjectURL(url);
    return `已导出 ${ids.length} 个实例的连接信息（含 MQTT 凭据，请勿转发）。`;
  });

  const pageStart = total === 0 ? 0 : skip + 1;
  const pageEnd = Math.min(skip + PAGE_SIZE, total);

  return <section className="page">
    <div className="page-head">
      <div>
        <h2 className="page-title">运行实例</h2>
        <p className="page-sub">
          {teacher
            ? '全部实例按时间倒序。打开实例能看点位、曲线与故障注入；接线单与连接凭据仍只对本人开放。'
            : '你开的实例。开好后到「连接与接线」拿端口与令牌，用自己的程序连上来。'}
        </p>
      </div>
      <div className="page-actions">
        <Link className="btn ghost" to="/scenes"><Icon name="layers" /><span>场景库</span></Link>
        <button className="btn ghost" onClick={reload}>刷新</button>
      </div>
    </div>

    <section className="panel">
      <div className="panel-body">
        <div className="toolbar">
          {teacher && <select className="select" value={owner} aria-label="按归属筛选"
            onChange={event => { setOwner(event.target.value); setSkip(0); setSelected(new Set()); setMessage(''); page.reload(); }}>
            <option value="">全部归属</option>
            {owners.map(name => <option key={name} value={name}>{name}</option>)}
          </select>}
          <select className="select" value={status} aria-label="按状态筛选"
            onChange={event => { setStatus(event.target.value); setSkip(0); setSelected(new Set()); setMessage(''); page.reload(); }}>
            <option value="">全部状态</option>
            <option value="Running">运行中</option>
            <option value="Paused">已暂停</option>
          </select>
          {selected.size > 0 && <div className="row-actions">
            <span className="sub">已选 {selected.size} 个</span>
            <button className="btn sm primary" disabled={busy} onClick={activateSelected}>批量激活</button>
            <button className="btn sm ghost" disabled={busy} onClick={stopSelected}>批量停止</button>
            <button className="btn sm ghost" disabled={busy} onClick={exportSelected}>导出连接信息（CSV）</button>
          </div>}
          {teacher && selected.size === 0 && <span className="sub">教师可以查看实例状态与归属；接线单与连接凭据仍只对本人开放。</span>}
        </div>
        {message && <p className="sub" style={{ marginTop: 8 }}>{message}</p>}
      </div>
    </section>

    <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">实例</h3>
        <span className="sub">共 {total} 个{total > 0 ? `，当前 ${pageStart}–${pageEnd}` : ''}</span>
      </div>
      <div className="panel-body flush">
        {!page.data ? <p className="sub" style={{ padding: 16 }}>正在加载…</p>
          : runs.length === 0 ? <div className="empty">
            <div className="empty-title">当前没有运行中的实例</div>
            <div className="empty-sub">到场景库选一个场景，点「开实例」即可展开一份设备副本。</div>
            <div className="empty-act"><Link className="btn primary" to="/scenes">去场景库</Link></div>
          </div> : <div className="table-wrap">
            <table className="data">
              <thead><tr>
                <th style={{ width: 32 }}>
                  <input type="checkbox" aria-label="全选当前页"
                    checked={runs.length > 0 && selected.size === runs.length}
                    onChange={toggleAll} />
                </th>
                <th>实例</th><th>状态</th><th>激活</th><th>仿真时钟</th>
                {teacher && <th>归属</th>}
                <th>创建时间</th><th></th>
              </tr></thead>
              <tbody>
                {runs.map(run => <tr key={run.id}>
                  <td>
                    <input type="checkbox" aria-label={`选择 ${run.name}`}
                      checked={selected.has(run.id)}
                      onChange={() => toggleOne(run.id)} />
                  </td>
                  <td>
                    <Link className="link strong" to={`/runs/${encodeURIComponent(run.id)}`}>{run.name}</Link>
                    <div className="sub mono">#{run.id} · {run.componentCount} 个组件</div>
                  </td>
                  <td>{stateBadge(run)}</td>
                  <td>
                    {run.modbusActivated
                      ? <span className="ok-text">已激活</span>
                      : <span className="muted">未激活</span>}
                  </td>
                  <td className="mono">{run.simTime || '—'}</td>
                  {teacher && <td className="sub">{run.ownerId}</td>}
                  <td className="sub mono">
                    <time dateTime={run.createdAt}>{time.format(new Date(run.createdAt))}</time>
                  </td>
                  <td className="ta-r">
                    <div className="row-actions">
                      {sharedRunIds.has(run.id) && <span className="badge violet">共享</span>}
                      <Link className="btn sm ghost" to={`/runs/${encodeURIComponent(run.id)}`}>
                        {run.ownerId === user.userName || sharedRunIds.has(run.id) ? '打开接线单' : '查看控制台'}
                      </Link>
                    </div>
                  </td>
                </tr>)}
              </tbody>
            </table>
          </div>}
      </div>
      {total > PAGE_SIZE && <div className="panel-head">
        <span className="sub">第 {skip / PAGE_SIZE + 1} 页 / 共 {Math.ceil(total / PAGE_SIZE)} 页</span>
        <div className="row-actions">
          <button className="btn sm ghost" disabled={skip === 0}
            onClick={() => { setSkip(Math.max(0, skip - PAGE_SIZE)); setSelected(new Set()); page.reload(); }}>上一页</button>
          <button className="btn sm ghost" disabled={skip + PAGE_SIZE >= total}
            onClick={() => { setSkip(skip + PAGE_SIZE); setSelected(new Set()); page.reload(); }}>下一页</button>
        </div>
      </div>}
    </section>
  </section>;
}
