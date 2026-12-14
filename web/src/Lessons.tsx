import { useState, type FormEvent } from 'react';
import type { Api, Lesson, Publication } from './api/client';
import { Loading, Version, useAction, useLoad } from './ui';

const time = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'medium', timeStyle: 'short' });

function LessonInfo({ lesson }: { lesson: Lesson }) {
  return <div className="lessonInfo">
    <div className="meta"><Version hash={lesson.snapshotHash} />
      <time dateTime={lesson.publishedAt}>{time.format(new Date(lesson.publishedAt))}</time>
    </div>
    <h3>{lesson.title}</h3>
    {lesson.instructions && <p className="instructions">{lesson.instructions}</p>}
  </div>;
}

function names(text: string) {
  return text.split(/[\s,，;；]+/).filter(Boolean);
}

export function Publish({ api }: { api: Api }) {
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
    const draft: Publication = {
      title: String(data.get('title')).trim(),
      instructions: String(data.get('instructions')).trim(),
      studentUserNames: recipients,
      sceneTemplateId: scene ? Number(scene) : null,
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
          <label>实验标题<input name="title" placeholder="例：温室分区测温与通风" maxLength={128} required /></label>
          <label>场景模板
            <select value={scene} onChange={e => setScene(e.target.value)}>
              <option value="">内置首课 · 三支温度探头与风机</option>
              {templates.data?.map(t => <option key={t.id} value={t.id}>{t.name} · {t.ownerId} · #{t.id}</option>)}
            </select>
          </label>
          {!templates.data && <Loading {...templates} />}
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
          <LessonInfo key={lesson.id} lesson={lesson} />)}</div>}
    </section>
  </div>;
}

export type Selection = { lesson: Lesson; runId: string };

export function Assignments({ api, open }: { api: Api; open: (selection: Selection) => void }) {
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
          <button className="primary" onClick={() => enter(lesson)} disabled={action.pending}>
            {active === lesson.id && action.pending ? '打开中…' : lesson.runId ? '打开接线单' : '领取实验'}
          </button>
        </article>)}</div>}
  </section>;
}
