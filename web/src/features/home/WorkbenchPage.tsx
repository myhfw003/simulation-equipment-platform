import { Link, useNavigate } from 'react-router';
import { useAuth } from '../../app/auth';
import { useState } from 'react';
import { Loading, Version, useAction, useLoad } from '../../components/common/feedback';

const time = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'medium', timeStyle: 'short' });

/** 工作台只回答一个问题：我现在能干什么。 */
export function WorkbenchPage() {
  const { api, user } = useAuth();
  const navigate = useNavigate();
  const lessons = useLoad(api.lessons);
  const runs = useLoad(api.runs);
  const create = useAction();
  const [practiceName, setPracticeName] = useState('温室教学箱');

  // 自由练习：不挂课次，用内置场景开一个自己的实例。
  async function openPractice() {
    const run = await api.createRun(practiceName.trim() || '温室教学箱');
    navigate(`/runs/${encodeURIComponent(run.id)}`);
  }

  if (!user) return null;
  const teacher = user.role !== 'Student';
  const mine = lessons.data ?? [];
  const claimed = mine.filter(lesson => lesson.runId);
  const waiting = mine.filter(lesson => !lesson.runId);

  return <div className="columns">
    <section>
      <h1>工作台</h1>
      {teacher
        ? <>
          <div className="panel">
            <h2>下一步</h2>
            <p className="muted">发布一份课次，学生领取后用自己的程序采集；再回到这里巡视各组状态。</p>
            <div className="buttons">
              <Link className="buttonLink" to="/lessons">发布实验</Link>
              <Link className="buttonLink" to="/runs">巡视实例</Link>
            </div>
          </div>
          <div className="panel">
            <h2>最近发布</h2>
            {!lessons.data ? <Loading {...lessons} /> : mine.length === 0
              ? <p className="empty">还没有发布过实验。</p>
              : <ul className="plainList">
                {mine.slice(0, 5).map(lesson =>
                  <li key={lesson.id}>
                    <strong>{lesson.title}</strong>
                    <Version hash={lesson.snapshotHash} />
                    <time dateTime={lesson.publishedAt}>{time.format(new Date(lesson.publishedAt))}</time>
                  </li>)}
              </ul>}
          </div>
        </>
        : <>
          <div className="panel">
            <h2>下一步</h2>
            <p className="muted">领取课次后拿到接线单，用你自己的程序接 Modbus 与 MQTT。</p>
            <div className="buttons">
              <Link className="buttonLink" to="/lessons">我的实验</Link>
            </div>
          </div>
          <div className="panel">
            <h2>自由练习</h2>
            <p className="muted">
              不挂课次，用内置的《温室教学箱》开一个自己的实例：自己拿点表、自己接线采集。
            </p>
            <label>实例名称
              <input value={practiceName} maxLength={64}
                onChange={event => setPracticeName(event.target.value)}
                aria-label="自由练习实例名称" />
            </label>
            {create.error && <p role="alert">{create.error}</p>}
            <div className="buttons">
              <button className="primary" disabled={create.pending}
                onClick={() => void create.run(openPractice)}>
                {create.pending ? '创建中…' : '用《温室教学箱》开一个实例'}
              </button>
            </div>
          </div>
          <div className="panel">
            <h2>待领取</h2>
            {waiting.length === 0
              ? <p className="empty">暂时没有待领取的实验。老师发布后刷新即可。</p>
              : <ul className="plainList">
                {waiting.map(lesson =>
                  <li key={lesson.id}>
                    <strong>{lesson.title}</strong>
                    <small>发布人 · {lesson.ownerId}</small>
                  </li>)}
              </ul>}
          </div>
        </>}

      {claimed.length > 0 && <div className="panel">
        <h2>我的实例</h2>
        <ul className="plainList">
          {claimed.map(lesson =>
            <li key={lesson.id}>
              <Link to={`/runs/${lesson.runId}`}>{lesson.title}</Link>
              <span className="state on">实例运行中</span>
            </li>)}
        </ul>
      </div>}
    </section>

    <section>
      <div className="sectionTitle"><h2>运行实例</h2>
        <button className="plain" onClick={runs.reload}>刷新</button>
      </div>
      {!runs.data ? <Loading {...runs} /> : runs.data.length === 0
        ? <p className="empty">当前没有运行中的实例。</p>
        : <div className="panel list">
          {runs.data.map(run =>
            <div className="publication" key={run.id}>
              <div className="row">
                <strong>{run.name}</strong>
                <span className={'state' + (run.state === 'Running' ? ' on' : '')}>{run.state}</span>
                {teacher && <small>归属 · {run.ownerId}</small>}
              </div>
              <div className="meta">
                <code>{run.id}</code>
                <span>{run.modbusActivated ? 'Modbus 已激活' : 'Modbus 未激活'}</span>
              </div>
            </div>)}
        </div>}
    </section>
  </div>;
}
