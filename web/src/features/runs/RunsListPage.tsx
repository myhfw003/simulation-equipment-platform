import { useMemo, useState } from 'react';
import { Link } from 'react-router';
import { useAuth } from '../../app/auth';
import { useLoad } from '../../components/common/feedback';
import { Icon } from '../../components/common/Icon';
import type { Run } from '../../lib/api';

const time = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'medium', timeStyle: 'short' });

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
 */
export function RunsListPage() {
  const { api, user } = useAuth();
  const [owner, setOwner] = useState('');
  const load = useLoad(() => api.runs(owner || undefined));
  const runs = useLoad(api.runs);
  // 共享实例：参与者不是归属者，但照样要能进去。
  const instances = useLoad(api.sceneInstances);

  const teacher = user?.role !== 'Student';
  const owners = [...new Set((runs.data ?? []).map(run => run.ownerId))];
  const sharedRunIds = new Set((instances.data ?? []).map(instance => instance.runId));

  const list = useMemo(() => {
    const items = load.data ?? [];
    return [...items].reverse();
  }, [load.data]);

  if (!user) return null;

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
        <button className="btn ghost" onClick={() => { load.reload(); runs.reload(); }}>刷新</button>
      </div>
    </div>

    {teacher && <section className="panel">
      <div className="panel-body">
        <div className="toolbar">
          <select className="select" value={owner} aria-label="按归属筛选"
            onChange={event => { setOwner(event.target.value); load.reload(); }}>
            <option value="">全部归属</option>
            {owners.map(name => <option key={name} value={name}>{name}</option>)}
          </select>
          <span className="sub">教师可以查看实例状态与归属；接线单与连接凭据仍只对本人开放。</span>
        </div>
      </div>
    </section>}

    <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">实例</h3>
        <span className="sub">共 {list.length} 个</span>
      </div>
      <div className="panel-body flush">
        {!load.data ? <p className="sub" style={{ padding: 16 }}>正在加载…</p>
          : list.length === 0 ? <div className="empty">
            <div className="empty-title">当前没有运行中的实例</div>
            <div className="empty-sub">到场景库选一个场景，点「开实例」即可展开一份设备副本。</div>
            <div className="empty-act"><Link className="btn primary" to="/scenes">去场景库</Link></div>
          </div> : <div className="table-wrap">
            <table className="data">
              <thead><tr>
                <th>实例</th><th>状态</th><th>激活</th><th>仿真时钟</th>
                {teacher && <th>归属</th>}
                <th>创建时间</th><th></th>
              </tr></thead>
              <tbody>
                {list.map(run => <tr key={run.id}>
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
    </section>
  </section>;
}
