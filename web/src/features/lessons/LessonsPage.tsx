import { useNavigate } from 'react-router';
import { useAuth } from '../../app/auth';
import { useState, type FormEvent } from 'react';
import type { Api, Lesson, Publication, User } from '../../lib/api';
import { Loading, Version, useAction, useLoad } from '../../components/common/feedback';
import { ReviewButton } from './ExperimentPanel';

const time = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'medium', timeStyle: 'short' });

function LessonInfo({ lesson }: { lesson: Lesson }) {
  return <div className="lessonInfo">
    <div className="meta"><Version hash={lesson.snapshotHash} />
      {lesson.experimentKind === 'heat' && <span className="heatLabel">内置示例 · 温室升温</span>}
      <time dateTime={lesson.publishedAt}>{time.format(new Date(lesson.publishedAt))}</time>
    </div>
    <h3>{lesson.title}</h3>
    {lesson.instructions && <p className="instructions">{lesson.instructions}</p>}
  </div>;
}

function names(text: string) {
  return text.split(/[\s,，;；]+/).filter(Boolean);
}

export function Publish({ api, user }: { api: Api; user: User }) {
  const templates = useLoad(api.templates);
  const published = useLoad(api.lessons);
  const action = useAction();
  const [scene, setScene] = useState('');
  const [students, setStudents] = useState('');
  const [created, setCreated] = useState<Lesson>();
  const recipients = names(students);
  const distinct = new Set(recipients);
  const duplicate = distinct.size !== recipients.length;

  function publish(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = event.currentTarget;
    const data = new FormData(form);
    // 内置示例用 probeMap 选择，已有模板只发送 sceneTemplateId。
    // 两个入口互斥，不能把上一次示例的接线方案套到教师自己的模板上。
    const draft: Publication = {
      title: String(data.get('title')).trim(),
      instructions: String(data.get('instructions')).trim(),
      studentUserNames: recipients,
      sceneTemplateId: scene && scene !== 'heat' ? Number(scene) : null,
      ...(scene === 'heat' && { probeMap: 'heat' }),
      ...(!scene && { probeMap: data.get('probeMap') === 'B' ? 'B' : 'A' }),
    };
    setCreated(undefined);
    void action.run(async () => {
      if (!draft.title) throw new Error('请填写实验标题。');
      if (!recipients.length || duplicate) throw new Error('请填写不重复的学生用户名。');
      const lesson = await api.publish(draft);
      setCreated(lesson);
      form.reset();
      setStudents('');
      setScene('');
      published.reload();
    });
  }

  return <div className="columns">
    <section>
      <h1>发布实验</h1>
      <form className="panel" onSubmit={publish}>
        <fieldset className="stack" disabled={action.pending}>
          <label>实验标题<input name="title" placeholder="例：多点采集与异常检测" maxLength={128} required /></label>
          <label>场景模板
            <select value={scene} onChange={e => setScene(e.target.value)}>
              <option value="">内置示例 · 三支温度探头与风机</option>
              <option value="heat">内置示例 · 温室升温</option>
              {!!templates.data?.length && <optgroup label="我的模板与公开模板">
                {templates.data.map(t => <option key={t.id} value={t.id}>{t.name} · {t.ownerId} · #{t.id}</option>)}
              </optgroup>}
            </select>
          </label>
          {!templates.data && <Loading {...templates} />}
          {scene === 'heat' && <p className="heatNote">学生编程识别超温、停测与恢复。发布后可逐次对照仿真事件和程序上报。</p>}
          {!scene && <fieldset className="mapping">
            <legend>首课点表</legend>
            <label><input type="radio" name="probeMap" value="A" defaultChecked />A · 默认</label>
            <label><input type="radio" name="probeMap" value="B" />B · 对调后两支探头的地址</label>
          </fieldset>}
          <label>学生用户名
            <textarea rows={2} value={students} onChange={e => setStudents(e.target.value)}
              placeholder="粘贴名单，用换行、逗号或空格分隔" spellCheck={false}
              aria-invalid={duplicate} aria-describedby="names" required />
            <small id="names" className={duplicate ? 'invalid' : ''}>
              {duplicate ? '存在重复用户名，请去重后再发布。' : '已选 ' + distinct.size + ' 人，区分大小写'}
            </small>
          </label>
          <label>实验说明（选填）<textarea rows={2} name="instructions" maxLength={4096} /></label>
          <button className="primary" disabled={duplicate}>{action.pending ? '正在发布…' : '发布给学生'}</button>
        </fieldset>
        {action.error && <p role="alert">{action.error}</p>}
        {created && <p className="success" role="status">已发布「{created.title}」 · <Version hash={created.snapshotHash} /></p>}
      </form>
    </section>
    <section>
      <div className="sectionTitle"><h2>已发布</h2><button className="plain" onClick={published.reload}>刷新</button></div>
      {!published.data ? <Loading {...published} /> : published.data.length === 0
        ? <p className="empty">还没有发布实验。</p>
        : <div className="panel list">{published.data.map(lesson =>
          <div key={lesson.id} className="publication">
            <LessonInfo lesson={lesson} />
            {lesson.experimentKind === 'heat' &&
              <ReviewButton lesson={lesson} user={user} api={api} />}
          </div>)}</div>}
    </section>
  </div>;
}

export type Selection = { lesson: Lesson; runId: string };

export function Assignments({ api, user, open }: { api: Api; user: User; open: (selection: Selection) => void }) {
  const assigned = useLoad(api.lessons);
  const action = useAction();
  const [active, setActive] = useState<number>();
  function enter(lesson: Lesson) {
    setActive(lesson.id);
    void action.run(async () => {
      if (lesson.runId) return open({ lesson, runId: lesson.runId });
      const claim = await api.claim(lesson.id);
      if (claim.lessonId !== lesson.id || claim.snapshotHash !== lesson.snapshotHash || !claim.runId)
        throw new Error('实验版本已变更，请刷新列表。');
      open({ lesson, runId: claim.runId });
    });
  }

  return <section>
    <div className="sectionTitle"><h1>我的实验</h1>
      <button onClick={assigned.reload} disabled={action.pending}>刷新列表</button>
    </div>
    {!assigned.data ? <Loading {...assigned} /> : assigned.data.length === 0
      ? <p className="empty">还没有分配给你的实验。老师发布后，刷新列表即可领取。</p>
      : <div className="cards">{assigned.data.map(lesson =>
        <article className="panel" key={lesson.id}>
          <div className="row"><span className={'state' + (lesson.runId ? ' on' : '')}>
            {lesson.runId ? '实例运行中' : '可领取'}</span><small>发布人 · {lesson.ownerId}</small>
          </div>
          <LessonInfo lesson={lesson} />
          {active === lesson.id && action.error && <p role="alert">{action.error}</p>}
          <div className="buttons">
            <button className="primary" onClick={() => enter(lesson)} disabled={action.pending}>
              {active === lesson.id && action.pending ? '打开中…' : lesson.runId ? '打开接线单' : '领取实验'}
            </button>
            {lesson.experimentKind === 'heat' && <ReviewButton lesson={lesson} user={user} api={api} />}
          </div>
        </article>)}</div>}
  </section>;
}

/** 课次路由：学生看到「我的实验」，教师与管理员看到发布入口。 */
export function LessonsRoute() {
  const { api, user } = useAuth();
  const navigate = useNavigate();
  if (!user) return null;
  return user.role === 'Student'
    ? <Assignments api={api} user={user}
        open={selection => navigate(`/runs/${encodeURIComponent(selection.runId)}`)} />
    : <Publish api={api} user={user} />;
}
