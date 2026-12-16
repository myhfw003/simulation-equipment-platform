import { Link } from 'react-router';
import { useAuth } from '../../app/auth';
import { Loading, useLoad } from '../../components/common/feedback';

const time = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'medium', timeStyle: 'short' });

/**
 * 工作台只回答一个问题：我现在能干什么。
 *
 * 平台是通用的虚拟设备平台：先有场景，再开实例，然后用自己的程序连上去。
 */
export function WorkbenchPage() {
  const { api, user } = useAuth();
  const scenes = useLoad(api.scenes);
  const runs = useLoad(() => api.runs());

  if (!user) return null;
  const teacher = user.role !== 'Student';
  const mine = scenes.data ?? [];
  const instances = (runs.data ?? []).filter(run => run.ownerId === user.userName);

  return <div className="columns">
    <section>
      <h1>工作台</h1>
      <div className="panel">
        <h2>下一步</h2>
        <p className="muted">
          {teacher
            ? '先建一个场景——定好要几种设备、各几台，再开一个实例，连接地址与点表自动生成。'
            : '从场景里开一个属于你的实例，拿到地址与点表，用你自己的程序连上去采集。'}
        </p>
        <div className="buttons">
          <Link className="buttonLink" to="/scenes">场景</Link>
          <Link className="buttonLink" to="/runs">我的实例</Link>
        </div>
      </div>

      <div className="panel">
        <h2>我的场景</h2>
        {!scenes.data ? <Loading {...scenes} /> : mine.length === 0
          ? <p className="empty">还没有场景。先建一个：选几种设备、各要几台。</p>
          : <ul className="plainList">
            {mine.slice(0, 5).map(scene =>
              <li key={scene.id}>
                <strong>{scene.name}</strong>
                <small className="muted">
                  {scene.devices.reduce((sum, item) => sum + item.count, 0)} 台设备
                </small>
                <time dateTime={scene.updatedAt}>{time.format(new Date(scene.updatedAt))}</time>
              </li>)}
          </ul>}
        <div className="buttons">
          <Link className="buttonLink" to="/scenes">全部场景</Link>
        </div>
      </div>
    </section>

    <section>
      <div className="panel">
        <h2>我的实例</h2>
        {!runs.data ? <Loading {...runs} /> : instances.length === 0
          ? <p className="empty">现在没有你的实例。去场景里开一个。</p>
          : <ul className="plainList">
            {instances.slice(0, 8).map(run =>
              <li key={run.id}>
                <Link to={`/runs/${encodeURIComponent(run.id)}`}>{run.name}</Link>
                <span className={'state' + (run.state === 'Running' ? ' on' : '')}>{run.state}</span>
                <small className="muted">{run.componentCount} 个组件</small>
                <time dateTime={run.createdAt}>{time.format(new Date(run.createdAt))}</time>
              </li>)}
          </ul>}
      </div>
      {teacher && <div className="panel">
        <h2>巡视</h2>
        <p className="muted">教师可以查看所有实例的状态与归属，并给实例注入故障。</p>
        <div className="buttons">
          <Link className="buttonLink" to="/runs">全部实例</Link>
        </div>
      </div>}
    </section>
  </div>;
}
