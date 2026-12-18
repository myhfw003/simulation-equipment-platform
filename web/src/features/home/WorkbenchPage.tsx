import { useMemo } from 'react';
import { Link } from 'react-router';
import { useAuth } from '../../app/auth';
import { useLoad } from '../../components/common/feedback';
import { Icon } from '../../components/common/Icon';
import type { Run, Scene } from '../../lib/api';

/** 实例状态的徽标。 */
function stateBadge(run: Run) {
  if (run.state === 'Running') return <span className="badge ok"><i className="dot" />运行中</span>;
  if (run.state === 'Paused') return <span className="badge warn"><i className="dot" />已暂停</span>;
  if (run.state === 'Stopped') return <span className="badge muted"><i className="dot" />已停止</span>;
  return <span className="badge signal"><i className="dot" />{run.state}</span>;
}

/** 仿真时钟。格式是 HH:MM:SS。 */
function clockOf(run: Run) {
  return run.simTime || '—';
}

/** 一台设备的台数。 */
function deviceCount(scene: Scene) {
  return scene.devices.reduce((sum, item) => sum + item.count, 0);
}

/**
 * 工作台只回答一个问题：我现在能干什么。
 *
 * 平台是通用的虚拟设备平台：先有场景，再开实例，然后用自己的程序连上去。
 */
export function WorkbenchPage() {
  const { api, user } = useAuth();
  const scenes = useLoad(api.scenes);
  const runs = useLoad(() => api.runs());
  const students = useLoad(() => user && user.role !== 'Student' ? api.students() : Promise.resolve([]));

  const teacher = user?.role !== 'Student';
  const all = runs.data ?? [];
  const mine = all.filter(run => run.ownerId === user?.userName);
  const sceneList = scenes.data ?? [];
  const publicScenes = sceneList.filter(scene => scene.isPublic);
  const ownScenes = sceneList.filter(scene => scene.ownerId === user?.userName);
  const running = all.filter(run => run.state === 'Running');
  const pendingActivation = running.filter(run => !run.modbusActivated);

  const scope = teacher ? all : mine;
  const recent = useMemo(() => [...scope].reverse().slice(0, 5), [scope]);

  const todos = useMemo(() => {
    const items: string[] = [];
    for (const run of scope) {
      if (run.state === 'Running' && !run.modbusActivated) {
        items.push(`「${run.name}」运行中，但 Modbus 尚未激活——学生要用自己的程序连上来，得先激活。`);
      }
      if (run.state === 'Paused') {
        items.push(`「${run.name}」已暂停在仿真 ${clockOf(run)}，恢复时钟后曲线才会前进。`);
      }
    }
    return items;
  }, [scope]);

  const quickScene = publicScenes[0] ?? ownScenes[0];

  if (!user) return null;

  return <section className="page">
    <div className="page-head">
      <div>
        <h2 className="page-title">你好，{user.displayName}</h2>
        <p className="page-sub">
          {teacher
            ? '全部实例概况、异常与待办都在这里汇总；连接凭据、接线单、激活、写入与时钟控制仍然只属于实例归属者。'
            : '从这里开实例、拿连接信息，再用自己的程序把数据采上来。'}
        </p>
      </div>
      <div className="page-actions">
        <Link className="btn ghost" to="/scenes/new"><Icon name="plus" /><span>新建场景</span></Link>
      </div>
    </div>

    <div className="stat-row">
      {teacher ? <>
        <div className="stat-card">
          <div className="stat-label">全部实例</div>
          <div className="stat-value mono">{all.length}</div>
          <div className="stat-sub">所有学生与教师的实例</div>
        </div>
        <div className="stat-card">
          <div className="stat-label">运行中实例</div>
          <div className="stat-value mono">{running.length}</div>
          <div className="stat-sub">暂停的实例不推进仿真时钟</div>
        </div>
        <div className="stat-card">
          <div className="stat-label">未激活</div>
          <div className="stat-value mono">{pendingActivation.length}</div>
          <div className="stat-sub">运行中但尚未激活 Modbus</div>
        </div>
        <div className="stat-card">
          <div className="stat-label">公开场景</div>
          <div className="stat-value mono">{publicScenes.length}</div>
          <div className="stat-sub">谁都能拿去开实例</div>
        </div>
      </> : <>
        <div className="stat-card">
          <div className="stat-label">我的实例</div>
          <div className="stat-value mono">{mine.length}</div>
          <div className="stat-sub">含已停止的</div>
        </div>
        <div className="stat-card">
          <div className="stat-label">运行中</div>
          <div className="stat-value mono">{mine.filter(run => run.state === 'Running').length}</div>
          <div className="stat-sub">暂停的实例不推进仿真时钟</div>
        </div>
        <div className="stat-card">
          <div className="stat-label">已激活 Modbus</div>
          <div className="stat-value mono">{mine.filter(run => run.modbusActivated).length}</div>
          <div className="stat-sub">激活后端口才接受连接</div>
        </div>
        <div className="stat-card">
          <div className="stat-label">可选场景</div>
          <div className="stat-value mono">{publicScenes.length + ownScenes.length}</div>
          <div className="stat-sub">公开场景 + 你自己的私有场景</div>
        </div>
      </>}
    </div>

    <section className="hero-card">
      <div className="hero-copy">
        <span className="kicker mono">{teacher ? 'CONSOLE · 巡视与演示' : 'QUICK START · 快速开始'}</span>
        <h3>{teacher
          ? '先看运行概况，再决定要不要开共享实例'
          : quickScene
            ? `用《${quickScene.name}》开一个实例`
            : '先建一个场景，再开实例'}</h3>
        <p>{teacher
          ? '教师与管理员可以查看全部实例的点位、曲线与故障注入；但连接凭据、接线单、激活、写入与时钟控制仍然只属于实例所有者——平台不替成员激活连接。'
          : quickScene
            ? '开好后到「连接与接线」拿端口和令牌，用你自己的程序连上来。'
            : '场景决定要几种设备、各几台。开实例时地址与点表自动排好，不用手工接线。'}</p>
      </div>
      <div className="hero-side">
        <div className="hero-meta mono">
          {quickScene
            ? `${deviceCount(quickScene)} 台设备 · 独立副本 · 独立端口`
            : `${sceneList.length} 个场景 · ${all.length} 个实例`}
        </div>
        <div className="od-row">
          <Link className="btn ghost" to="/scenes">去场景库</Link>
          <Link className="btn primary" to="/runs"><Icon name="play" /><span>查看运行实例</span></Link>
        </div>
      </div>
    </section>

    <div className="home-grid">
      <div className="od-stack" style={{ '--od-gap': '16px' } as React.CSSProperties}>
        <section className="panel">
          <div className="panel-head">
            <h3 className="panel-title">{teacher ? '最近实例' : '我的实例'}</h3>
            <Link className="link sub" to="/runs">查看全部</Link>
          </div>
          <div className="panel-body flush">
            {recent.length === 0 ? <div className="empty">
              <div className="empty-title">还没有运行实例</div>
              <div className="empty-sub">到场景库选一个场景，点「开实例」即可展开一份设备副本。</div>
              <div className="empty-act"><Link className="btn primary" to="/scenes">去场景库</Link></div>
            </div> : <div className="table-wrap">
              <table className="data">
                <thead><tr>
                  <th>实例</th><th>状态</th><th>仿真时钟</th>
                  {teacher && <th>归属</th>}
                  <th></th>
                </tr></thead>
                <tbody>
                  {recent.map(run => <tr key={run.id}>
                    <td>
                      <Link className="link strong" to={`/runs/${encodeURIComponent(run.id)}`}>{run.name}</Link>
                      <div className="sub mono">#{run.id} · {run.componentCount} 个组件</div>
                    </td>
                    <td>{stateBadge(run)}</td>
                    <td className="mono">
                      {clockOf(run)}
                      <div className="sub">{run.modbusActivated ? '已激活' : '未激活'}</div>
                    </td>
                    {teacher && <td className="sub">{run.ownerId}</td>}
                    <td className="ta-r">
                      <Link className="btn sm ghost" to={`/runs/${encodeURIComponent(run.id)}`}>打开</Link>
                    </td>
                  </tr>)}
                </tbody>
              </table>
            </div>}
          </div>
        </section>

        {teacher && <section className="panel">
          <div className="panel-head">
            <h3 className="panel-title">成员动态</h3>
            <Link className="link sub" to="/runs">全部实例</Link>
          </div>
          <div className="panel-body">
            {(students.data ?? []).length === 0 ? <p className="sub">还没有学生账号。</p> : <div className="roster">
              {(students.data ?? []).map(student => {
                const own = all.filter(run => run.ownerId === student.userName);
                const active = own.filter(run => run.state !== 'Stopped');
                return <div className="roster-row" key={student.userName}>
                  <span className="avatar sm">{student.displayName.slice(0, 1)}</span>
                  <div className="roster-meta">
                    <b>{student.displayName}</b>
                    <span className="mono">{student.userName}</span>
                  </div>
                  <div className="roster-stat">
                    <span className={active.length ? 'ok-text' : 'muted'}>{active.length} 个未停止</span>
                    <span className="sub">
                      {own.filter(run => run.state === 'Running').length} 运行 ·
                      {' '}{own.filter(run => run.modbusActivated).length} 已激活
                    </span>
                  </div>
                </div>;
              })}
            </div>}
          </div>
        </section>}
      </div>

      <div className="od-stack" style={{ '--od-gap': '16px' } as React.CSSProperties}>
        <section className="panel">
          <div className="panel-head">
            <h3 className="panel-title">待办</h3>
            <span className={'badge ' + (todos.length ? 'warn' : 'muted')}>{todos.length}</span>
          </div>
          <div className="panel-body">
            {todos.length === 0 ? <div className="empty sm">
              <div className="empty-title">没有需要处理的事项</div>
              <div className="empty-sub">
                {teacher ? '运行平稳，没有待处理的异常。' : '开一个实例开始实验，或者去看看场景库。'}
              </div>
            </div> : <ul className="todo-list">
              {todos.slice(0, 6).map((item, index) =>
                <li key={index} className={'todo ' + (item.includes('尚未激活') ? 'info' : 'warn')}>
                  <i className="dot" />
                  <div>{item}</div>
                </li>)}
            </ul>}
          </div>
        </section>

        <section className="panel">
          <div className="panel-head">
            <h3 className="panel-title">公开场景</h3>
            <Link className="link sub" to="/scenes">场景库</Link>
          </div>
          <div className="panel-body">
            {publicScenes.length === 0 ? <div className="empty sm">
              <div className="empty-title">暂无公开场景</div>
            </div> : <div className="od-stack" style={{ '--od-gap': '8px' } as React.CSSProperties}>
              {publicScenes.slice(0, 4).map(scene => <div className="mini-scene" key={scene.id}>
                <div className="mini-scene-main">
                  <Link className="link strong" to="/scenes">{scene.name}</Link>
                  <span className="sub">{deviceCount(scene)} 台设备</span>
                </div>
                <Link className="btn sm ghost" to="/scenes">开实例</Link>
              </div>)}
            </div>}
          </div>
        </section>
      </div>
    </div>
  </section>;
}
