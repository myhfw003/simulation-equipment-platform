import { useState } from 'react';
import { Link } from 'react-router';
import { useAuth } from '../../app/auth';
import { Loading, Version, useAction, useLoad } from '../../components/common/feedback';
import type { ClassroomLesson, ClassroomStopResult } from '../../lib/api';

const time = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'medium', timeStyle: 'short' });

/** 实例状态的显示文案与配色。 */
const STATE_LABEL: Record<string, string> = {
  Running: '运行中', Paused: '已暂停', Stopping: '停止中',
  已结束: '已结束', 未领取: '未领取', 领取中: '领取中',
};

function stateText(state: string | null) {
  if (!state) return '未领取';
  return STATE_LABEL[state] ?? state;
}

/** 异常代码的短标签。表格里用短标签，展开说明在上面的异常提示里。 */
const WARNING_LABEL: Record<string, string> = {
  'never-activated': '未激活',
  'idle-timeout': '连接超时',
  'interrupted': '领取中断',
  'quota-full': '配额已满',
};

/**
 * 课堂总览：教师一屏看到各组状态，批量发课与批量收尾。
 */
export function ClassroomPage() {
  const { api, user } = useAuth();
  const classroom = useLoad(api.classroom);
  const templates = useLoad(api.templates);
  const action = useAction();
  const [title, setTitle] = useState('');
  const [scene, setScene] = useState('');
  const [picked, setPicked] = useState<string[]>([]);
  const [notice, setNotice] = useState('');
  const [stopped, setStopped] = useState<ClassroomStopResult>();

  if (!user) return null;

  const students = classroom.data?.students ?? [];
  const lessons = classroom.data?.lessons ?? [];
  const warnings = classroom.data?.warnings ?? [];

  function toggle(name: string) {
    setPicked(previous => previous.includes(name)
      ? previous.filter(item => item !== name)
      : [...previous, name]);
  }

  async function publish() {
    if (!title.trim()) throw new Error('请填写实验标题。');
    if (!picked.length) throw new Error('请至少勾选一位学生。');
    const lesson = await api.publish({
      title: title.trim(),
      instructions: '',
      studentUserNames: picked,
      sceneTemplateId: scene ? Number(scene) : null,
    });
    setTitle('');
    setPicked([]);
    setNotice(`已发布「${lesson.title}」给 ${picked.length} 位学生。`);
    classroom.reload();
  }

  async function stopRuns(runIds: string[]) {
    if (!runIds.length) throw new Error('请先选择要停止的实例。');
    const result = await api.stopRuns(runIds);
    setStopped(result);
    classroom.reload();
  }

  const runningIds = lessons.flatMap(lesson => lesson.assignments
    .filter(item => item.runState === 'Running' || item.runState === 'Paused')
    .map(item => item.runId!)
    .filter(Boolean));

  return <section>
    <div className="sectionTitle">
      <h1>课堂总览</h1>
      <button className="plain" onClick={classroom.reload}>刷新</button>
    </div>
    {notice && <p className="success" role="status">{notice}</p>}
    {stopped && <p className="success" role="status">
      已停止 {stopped.stopped} 个实例
      {stopped.alreadyStopped > 0 && `，${stopped.alreadyStopped} 个本来就没在跑`}
      {stopped.notFound > 0 && `，${stopped.notFound} 个已不在`}
    </p>}
    {action.error && <p role="alert">{action.error}</p>}

    {warnings.length > 0 && <div className="panel">
      <div className="sectionTitle"><h2>异常提示</h2>
        <span className="muted">{warnings.length} 条</span>
      </div>
      <ul className="plainList warningList">
        {warnings.map((warning, index) => <li key={index}>
          <span className="warningBadge">{WARNING_LABEL[warning.code] ?? warning.code}</span>
          <strong>{warning.studentUserName}</strong>
          <span>{warning.lessonTitle ?? '与课次无关'}</span>
          <small className="muted">{warning.text}</small>
        </li>)}
      </ul>
    </div>}

    <div className="panel">
      <div className="sectionTitle"><h2>批量发课</h2>
        {runningIds.length > 0 && <button className="danger"
          onClick={() => void action.run(() => stopRuns(runningIds))}
          disabled={action.pending}>
          收尾：停止全部运行中的实例（{runningIds.length}）
        </button>}
      </div>
      {!classroom.data ? <Loading {...classroom} /> : <>
        <div className="paramGrid">
          <label>实验标题
            <input value={title} maxLength={128} placeholder="例：多点采集与异常检测"
              onChange={event => setTitle(event.target.value)} aria-label="实验标题" />
          </label>
          <label>场景模板
            <select value={scene} onChange={event => setScene(event.target.value)} aria-label="场景模板">
              <option value="">内置示例 · 三支温度探头与风机</option>
              {templates.data?.map(template => <option key={template.id} value={template.id}>
                {template.name} · {template.ownerId}
              </option>)}
            </select>
          </label>
        </div>
        {students.length === 0
          ? <p className="empty">还没有学生账号。先让管理员导入学生名册。</p>
          : <div className="roster">
            {students.map(student => <label key={student.userName} className="inline">
              <input type="checkbox" checked={picked.includes(student.userName)}
                onChange={() => toggle(student.userName)}
                aria-label={`勾选 ${student.displayName}`} />
              {student.displayName}<small className="muted"> {student.userName}</small>
            </label>)}
          </div>}
        <div className="buttons">
          <button className="primary" disabled={action.pending || !students.length}
            onClick={() => void action.run(publish)}>
            {action.pending ? '处理中…' : `发布给选中的 ${picked.length} 人`}
          </button>
          <button className="plain" onClick={() => setPicked(students.map(item => item.userName))}>
            全选学生
          </button>
          <button className="plain" onClick={() => setPicked([])}>清空选择</button>
        </div>
      </>}
    </div>

    {lessons.length === 0 ? <p className="empty">还没有发布课次。</p> : lessons.map(lesson =>
      <LessonBoard key={lesson.id} lesson={lesson}
        onStop={runId => action.run(async () => { await api.stopRuns([runId]); classroom.reload(); })} />)}
  </section>;
}

/** 一个课次下每个学生的状态。 */
function LessonBoard({ lesson, onStop }: {
  lesson: ClassroomLesson;
  onStop: (runId: string) => Promise<void>;
}) {
  const running = lesson.assignments.filter(item => item.runState === 'Running' || item.runState === 'Paused');
  const done = lesson.assignments.filter(item => item.runState === '已结束');
  const missing = lesson.assignments.filter(item => !item.claimed);

  return <div className="panel">
    <div className="sectionTitle">
      <h2>{lesson.title}</h2>
      <span className="muted">
        <Version hash={lesson.snapshotHash} />
        <time dateTime={lesson.publishedAt}>{time.format(new Date(lesson.publishedAt))}</time>
      </span>
    </div>
    <p className="muted">
      运行中 {running.length} · 已结束 {done.length} · 未领取 {missing.length} · 共 {lesson.assignments.length} 人
      {lesson.experimentKind === 'heat' && ' · 内置示例 · 温室升温'}
    </p>
    <table className="tags">
      <thead><tr><th>学生</th><th>状态</th><th>实例</th><th>操作</th></tr></thead>
      <tbody>
        {lesson.assignments.map(item => <tr key={item.studentUserName}>
          <td>{item.studentUserName}</td>
          <td>
            <span className={'state' + (item.runState === 'Running' ? ' on' : '')}>
              {stateText(item.runState)}
            </span>
            {item.interrupted && <small className="muted"> 中断</small>}
            {item.warningCodes.map(code => <small key={code} className="warningBadge">
              {WARNING_LABEL[code] ?? code}
            </small>)}
          </td>
          <td><code className="mono">{item.runId ?? '—'}</code></td>
          <td>
            {item.runId && (item.runState === 'Running' || item.runState === 'Paused')
              ? <button className="danger" onClick={() => void onStop(item.runId!)}>停止</button>
              : <span className="muted">—</span>}
          </td>
        </tr>)}
      </tbody>
    </table>
    <p className="muted">
      想一次收尾整班，用上面的「停止全部运行中的实例」。
      <Link to="/runs"> 实例列表</Link>
    </p>
  </div>;
}
