import { useState } from 'react';
import { Link } from 'react-router';
import { useAuth } from '../../app/auth';
import { Loading, useLoad } from '../../components/common/feedback';

const time = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'medium', timeStyle: 'short' });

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

  if (!user) return null;
  const teacher = user.role !== 'Student';
  const owners = [...new Set((runs.data ?? []).map(run => run.ownerId))];
  const sharedRunIds = new Set((instances.data ?? []).map(instance => instance.runId));

  return <section>
    <div className="sectionTitle">
      <h1>运行实例</h1>
      <button className="plain" onClick={() => { load.reload(); runs.reload(); }}>刷新</button>
    </div>

    {teacher && <div className="panel">
      <label>按归属筛选
        <select value={owner} onChange={event => { setOwner(event.target.value); load.reload(); }}>
          <option value="">全部学生</option>
          {owners.map(name => <option key={name} value={name}>{name}</option>)}
        </select>
      </label>
      <small className="muted">教师可以查看实例状态与归属；接线单与连接凭据仍只对本人开放。</small>
    </div>}

    {!load.data ? <Loading {...load} /> : load.data.length === 0
      ? <p className="empty">当前没有运行中的实例。</p>
      : <div className="panel list">
        {load.data.map(run =>
          <div className="publication" key={run.id}>
            <div className="row">
              <strong>{run.name}</strong>
              <span className={'state' + (run.state === 'Running' ? ' on' : '')}>{run.state}</span>
              {teacher && <small>归属 · {run.ownerId}</small>}
            </div>
            <div className="meta">
              <code>{run.id}</code>
              <span>{run.componentCount} 个组件</span>
              <span>{run.modbusActivated ? 'Modbus 已激活' : 'Modbus 未激活'}</span>
              <time dateTime={run.createdAt}>{time.format(new Date(run.createdAt))}</time>
            </div>
            {run.ownerId === user.userName || sharedRunIds.has(run.id)
              ? <div className="buttons"><Link className="buttonLink" to={`/runs/${encodeURIComponent(run.id)}`}>打开接线单</Link></div>
              : teacher && <div className="buttons">
                <Link className="buttonLink" to={`/runs/${encodeURIComponent(run.id)}`}>查看控制台</Link>
              </div>}
          </div>)}
      </div>}
  </section>;
}
