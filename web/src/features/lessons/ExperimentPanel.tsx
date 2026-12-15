import { useCallback, useId, useRef, useState } from 'react';
import type { Api, AttemptDetail, Lesson, Trace, User } from '../../lib/api';
import { Loading, Version, useLoad } from '../../components/common/feedback';

type Props = { lesson: Lesson; user: User; api: Api };
const clock = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'short', timeStyle: 'medium' });
const readings: Record<string, string> = {
  overheat: '超温', offline: '停测', recovery: '恢复',
};
const actual: Record<string, string> = {
  'heat.on': '热源开启', 'heat.off': '热源关闭', 'probe.lost': '停测',
  'probe.restored': '恢复采样', overheat: '有效温度达到阈值',
};

function Timeline({ data, teacher }: { data: AttemptDetail; teacher: boolean }) {
  // 两列都使用该实例的仿真秒，不按浏览器时间或事件名配对。
  // 同秒并排只说明时间相同，不能据此判分；热源开启也不等于首次有效读数超限。
  const groups = new Map<number, { facts: Trace[]; reports: Trace[] }>();
  function append(point: Trace, lane: 'facts' | 'reports') {
    const second = point.elapsedSeconds;
    if (!groups.has(second)) groups.set(second, { facts: [], reports: [] });
    groups.get(second)![lane].push(point);
  }
  // 学生的 events 由服务端置空；此处只控制展示，不在前端推演或补全事件。
  if (teacher) data.events.forEach(point => append(point, 'facts'));
  data.observations.forEach(point => append(point, 'reports'));

  if (!groups.size) return <p className="empty">{teacher ? '还没有已发生的事件或上报。' : '这次尝试还没有收到程序上报。'}</p>;
  function entries(points: Trace[], labels: Record<string, string>) {
    return points.length === 0 ? '—' : points.map((point, index) =>
      <div key={index}>{labels[point.kind] ?? '其他事件'} <code>{point.tagId}</code></div>);
  }

  return <table className="timeline">
    <thead><tr>
      <th scope="col">仿真时间</th>
      {teacher && <th scope="col">仿真真值 · 已发生</th>}
      <th scope="col">{teacher ? '学生程序上报' : '我的程序上报'}</th>
    </tr></thead>
    <tbody>
      {[...groups.entries()].sort(([a], [b]) => a - b).map(([seconds, points]) =>
        <tr key={seconds}>
          <th scope="row"><code>+{seconds} s</code></th>
          {teacher && <td>{entries(points.facts, actual)}</td>}
          <td>{entries(points.reports, readings)}</td>
        </tr>)}
    </tbody>
  </table>;
}

function useAttempt({ api, lesson, runId }: Props & { runId: string }) {
  return useLoad(useCallback(async () => {
    const attempt = await api.attempt(lesson.id, runId);
    if (attempt.runId !== runId)
      throw new Error('记录与本次尝试不匹配。');
    return attempt;
  }, [api, lesson.id, runId]));
}

function Clock({ data }: { data: AttemptDetail }) {
  if (data.interrupted) return <span className="invalid">异常中断 · 记录可能不完整</span>;
  if (data.endedAt) return <span>已结束</span>;
  if (data.elapsedSeconds === null) return <span>等待首次激活</span>;
  return <span>仿真 +{data.elapsedSeconds} s</span>;
}

function AttemptView(props: Props & { runId: string }) {
  const { data, ...state } = useAttempt(props);
  if (!data) return <Loading {...state} />;
  const teacher = props.user.role !== 'Student';
  return <>
    <div className="meta">
      <code>{data.runId}</code>
      <Clock data={data} />
      {teacher && <span>已发生 {data.events.length} 项</span>}
      <span>已上报 {data.observations.length} 项</span>
    </div>
    <Timeline data={data} teacher={teacher} />
    <p className="muted">上报时间以服务器接收时的仿真时间为准。{teacher && '热源开启不等于测温超限。'}</p>
  </>;
}

function History(props: Props) {
  const { lesson, api, user } = props;
  const teacher = user.role !== 'Student';
  const [selected, choose] = useState('');
  const history = useLoad(useCallback(async () => {
    const result = await api.experiment(lesson.id);
    if (result.lessonId !== lesson.id || result.experimentKind !== 'heat') throw new Error('实验版本不匹配。');
    // 服务端按稳定账号 ID 决定可见范围。studentUserName 是领取时的快照，
    // 用它做二次筛选会丢掉改名前的本人记录，也不能据此授权同名新账号。
    return result.attempts.sort((a, b) => Date.parse(b.startedAt) - Date.parse(a.startedAt));
  }, [api, lesson.id]));
  const attempts = history.data;
  // 明确选过的尝试按 runId 保持选中。刷新时 useLoad 清空旧列表再重挂详情；
  // 切换尝试时 key 也要跟着换，避免旧请求晚到把上一轮结果显示在新实例下。
  const id = attempts?.find(a => a.runId === selected)?.runId ?? attempts?.[0]?.runId;

  return <>
    <div className="row">
      <Version hash={lesson.snapshotHash} />
      <button onClick={history.reload}>刷新记录</button>
    </div>
    {!attempts ? <Loading {...history} /> : !id
      ? <p className="empty">还没有尝试记录。</p>
      : <>
        <label>选择尝试（按领取时间排列）
          <select value={id} onChange={event => choose(event.target.value)}>
            {attempts.map(a => <option key={a.runId} value={a.runId}>
              {teacher && a.studentUserName + ' · '}{clock.format(new Date(a.startedAt))} · {a.interrupted ? '异常中断' : a.endedAt ? '已结束' : '未结束'} · {a.observationCount} 条上报 · {a.runId}
            </option>)}
          </select>
        </label>
        <AttemptView {...props} key={id} runId={id} />
      </>}
  </>;
}

export function ReviewButton(props: Props) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [open, setOpen] = useState(false);
  const title = useId();
  const label = props.user.role === 'Student' ? '我的记录' : '查看实验记录';
  return <>
    <button type="button" aria-haspopup="dialog" onClick={() => {
      setOpen(true);
      dialog.current?.showModal();
    }}>{label}</button>
    <dialog className="history" ref={dialog} aria-labelledby={title} onClose={() => setOpen(false)}>
      <div className="row"><h2 id={title}>{props.lesson.title} · {label}</h2>
        <button type="button" onClick={() => dialog.current?.close()}>关闭</button>
      </div>
      {open && <History {...props} />}
    </dialog>
  </>;
}

// 本页只查询学生程序的回执。由独立采集程序按接线单读设备，再用本人会话
// POST /api/runs/{runId}/experiment/observations；刷新只发 GET，不生成或重放上报。
export function HeatGuide(props: Props & { runId: string }) {
  const attempt = useAttempt(props);
  return <section className="panel guide">
    <div>
      <h2>内置示例 · 温室升温</h2>
      <ol>
        <li>准备好程序再点「激活实验」开始计时。MQTT 没有单独的激活步骤，激活前它推送的仍是未推进的冻结值；重复激活不会重置。</li>
        <li>每秒读取三支探头。只用有效样本判断温度是否达到 35.0 ℃，同时识别停测与恢复。</li>
        <li>由你的程序上报。停止后可重新领取，每次尝试单独保留。</li>
      </ol>
      <details>
        <summary>质量码与上报格式</summary>
        <p>质量码 0 正常、1 异常、2 不确定。停测时温度可能保留旧值，MQTT 消息时间不等于采样时间。</p>
        <p>程序用本人账号登录并保留会话，向同一服务器发送：</p>
        <code>POST /api/runs/{props.runId}/experiment/observations</code>
        <p>JSON 字段：<code>kind</code> 为 <code>overheat</code>（超温）、<code>offline</code>（停测）或 <code>recovery</code>（恢复）；<code>tagId</code> 填点表中的完整温度点位 ID。</p>
        <p>本机 Modbus 示例见 <code>samples/python-pymodbus/greenhouse_alarm.py</code>。传入 <code>--activate</code> 即可由程序启动计时，无需先点激活。</p>
      </details>
    </div>
    <div>
      <div className="row"><h2>本次程序上报</h2><button className="plain" onClick={attempt.reload}>刷新上报</button></div>
      {!attempt.data ? <Loading {...attempt} /> : <>
        <div className="meta"><Clock data={attempt.data} /><span>{attempt.data.observations.length} 条</span></div>
        <div className="recent"><Timeline data={attempt.data} teacher={false} /></div>
      </>}
      <ReviewButton {...props} />
    </div>
  </section>;
}
