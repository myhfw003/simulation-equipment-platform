import { useCallback, useEffect, useRef, useState } from 'react';
import type { Api, FaultKind, Snapshot, SnapshotTag } from '../../lib/api';
import { SEMANTIC_LABEL, label } from '../../lib/labels';
import { useAuth } from '../../app/auth';
import { useAction, useLoad } from '../../components/common/feedback';
import { TrendPanel, type TrendSample } from './TrendPanel';

const SPEEDS = [0.1, 0.5, 1, 2, 5, 10, 30, 60];

// 故障种类与说明。语义与后端一致：卡滞的质量戳仍是正常，学生只能靠时间戳判断。
const FAULTS: { kind: FaultKind; label: string; hint: string; needsMagnitude: boolean }[] = [
  { kind: 'offline', label: '断线', hint: '测量停止更新，质量置坏', needsMagnitude: false },
  { kind: 'stuck', label: '卡滞', hint: '测量停止更新，质量仍正常', needsMagnitude: false },
  { kind: 'drift', label: '漂移', hint: '读数每秒偏移一点', needsMagnitude: true },
  { kind: 'noise', label: '噪声', hint: '读数随机抖动', needsMagnitude: true },
];

/** 点位语义角色：测量值能承载故障，给定值不能。界面按它标注，学生据此判断。 */
function semanticLabel(semantic: string) {
  return label(SEMANTIC_LABEL, semantic);
}

function format(value: number) {
  if (!Number.isFinite(value)) return '—';
  return Math.abs(value) >= 100 ? value.toFixed(0) : value.toFixed(2);
}

/** 点位行：显示名、当前值、单位与质量；可写点位给出输入框。 */
function TagRow({ tag, api, runId, canWrite }: {
  tag: SnapshotTag; api: Api; runId: string; canWrite: boolean;
}) {
  const action = useAction();
  const [draft, setDraft] = useState('');
  const writable = canWrite && tag.access !== 'Read';

  async function write() {
    const value = Number(draft);
    if (!Number.isFinite(value)) throw new Error('请输入数字。');
    await api.writeTag(runId, tag.componentId, tag.tagName, value);
    setDraft('');
  }

  const quality = tag.quality === 'Good' ? '' :
    <span className={tag.quality === 'Bad' ? 'quality bad' : 'quality warn'}>{tag.quality}</span>;

  return <tr>
    <td>{tag.displayName}<small className="muted"> {tag.tagName}</small>
      <small className="muted"> · {semanticLabel(tag.semantic)}</small></td>
    <td className="mono">{format(tag.value)} {tag.unit}</td>
    <td>{quality}</td>
    <td>
      {writable ? <div className="row">
        <input
          type="number"
          value={draft}
          step="any"
          min={tag.min}
          max={tag.max}
          placeholder={format(tag.value)}
          onChange={event => setDraft(event.target.value)}
          aria-label={`写入 ${tag.displayName}`} />
        <button onClick={() => void action.run(write)} disabled={action.pending || !draft}>写入</button>
        {action.error && <span role="alert" className="invalid">{action.error}</span>}
      </div> : <span className="muted">只读</span>}
    </td>
  </tr>;
}

/**
 * 故障注入：给某个测量点位制造故障。
 * 只有测量点位能承载故障——给定值是人的意图，不该被设备故障篡改。
 */
function FaultPanel({ api, runId, tags }: { api: Api; runId: string; tags: SnapshotTag[] }) {
  const action = useAction();
  const [kind, setKind] = useState<FaultKind>('offline');
  const [magnitude, setMagnitude] = useState('1');
  const [duration, setDuration] = useState('60');
  const [target, setTarget] = useState('');

  // 只有测量点位可选。语义由后端给出，前端不按点位名猜。
  const measurable = tags.filter(tag => tag.semantic === 'Measurement');

  async function inject() {
    const [componentId, tagName] = target.split('|');
    if (!componentId || !tagName) throw new Error('请先选择要注入故障的点位。');
    const chosen = FAULTS.find(item => item.kind === kind)!;
    const span = Number(duration);
    await api.injectFault(
      runId, componentId, tagName, kind,
      chosen.needsMagnitude ? Number(magnitude) || 0 : 0,
      Number.isFinite(span) && span > 0 ? span : undefined);
  }

  if (!measurable.length) return null;

  return <div className="panel">
    <div className="sectionTitle"><h2>故障注入</h2>
      <span className="muted">教师现场给设备制造故障，学生据此排查</span>
    </div>
    <div className="row">
      <label className="inline">
        点位
        <select value={target} onChange={event => setTarget(event.target.value)}>
          <option value="">选择…</option>
          {measurable.map(tag => <option key={tag.componentId + '|' + tag.tagName} value={tag.componentId + '|' + tag.tagName}>
            {tag.componentId}.{tag.tagName}（{tag.displayName}）
          </option>)}
        </select>
      </label>
      <label className="inline">
        故障
        <select value={kind} onChange={event => setKind(event.target.value as FaultKind)}>
          {FAULTS.map(item => <option key={item.kind} value={item.kind}>{item.label}</option>)}
        </select>
      </label>
      <label className="inline">
        幅度
        <input
          type="number" value={magnitude} step="any" disabled={!FAULTS.find(item => item.kind === kind)?.needsMagnitude}
          onChange={event => setMagnitude(event.target.value)} aria-label="故障幅度" />
      </label>
      <label className="inline">
        持续（秒）
        <input type="number" value={duration} step="any" onChange={event => setDuration(event.target.value)} aria-label="持续秒数" />
      </label>
      <button onClick={() => void action.run(inject)} disabled={action.pending || !target}>注入</button>
    </div>
    <p className="muted">{FAULTS.find(item => item.kind === kind)?.hint}</p>
    {action.error && <p role="alert">{action.error}</p>}
  </div>;
}

/**
 * 实例控制台：点位树、写入与时钟控制。
 * 数据来自快照轮询；实时推送（SignalR）在 M2a-3 接入后替换轮询。
 *
 * 控件按权限收敛：时钟与写入只给归属者；教师巡视别人的实例时只能看点位并注入故障。
 */
export function RunConsole({ api, runId }: { api: Api; runId: string }) {
  const { user } = useAuth();
  const action = useAction();
  const [snapshot, setSnapshot] = useState<Snapshot>();
  const [history, setHistory] = useState<TrendSample[]>([]);
  const [error, setError] = useState('');
  const timer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);

  // 归属关系决定能做什么：写入与时钟归归属者，故障注入教师对任何实例都能做。
  const detail = useLoad(() => api.detail(runId));
  const isOwner = !!detail.data && detail.data.ownerId === user?.userName;
  const isTeacher = user?.role === 'Teacher' || user?.role === 'Admin';
  const canControl = isOwner;
  const canInject = isTeacher || isOwner;

  const load = useCallback(async () => {
    try {
      const next = await api.snapshot(runId);
      setSnapshot(next);
      setError('');
      // 趋势用的采样缓冲：仿真时刻没推进就不重复采（暂停时曲线也不该动）。
      setHistory(previous => {
        const last = previous[previous.length - 1];
        if (last && last.elapsed === next.elapsedSeconds) return previous;
        const sample: TrendSample = {
          elapsed: next.elapsedSeconds,
          values: new Map(next.tags.map(tag => [tag.componentId + '.' + tag.tagName, tag.value])),
        };
        const grown = [...previous, sample];
        return grown.length > 300 ? grown.slice(grown.length - 300) : grown;
      });
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '读取快照失败。');
    }
  }, [api, runId]);

  // 轮询：暂停时不必频繁刷新，但状态变化要立刻反映，所以仍然定时拉取。
  useEffect(() => {
    void load();
    timer.current = setInterval(() => { void load(); }, 1000);
    return () => { if (timer.current) clearInterval(timer.current); };
  }, [load]);

  const components = snapshot?.components ?? [];
  const tags = snapshot?.tags ?? [];
  const byComponent = new Map<string, SnapshotTag[]>();
  for (const tag of tags) {
    const list = byComponent.get(tag.componentId) ?? [];
    list.push(tag);
    byComponent.set(tag.componentId, list);
  }

  return <div className="console">
    {canInject && <FaultPanel api={api} runId={runId} tags={tags} />}

    {canControl ? <div className="panel">
      <div className="sectionTitle">
        <h2>时钟控制</h2>
        <span className="muted">
          {snapshot ? `仿真 ${snapshot.elapsedSeconds.toFixed(1)} 秒 · ${snapshot.simTime.slice(11, 19)}` : '读取中…'}
        </span>
      </div>
      <div className="buttons">
        {snapshot?.paused
          ? <button className="primary" onClick={() => void action.run(async () => { await api.resume(runId); await load(); })}>继续</button>
          : <button onClick={() => void action.run(async () => { await api.pause(runId); await load(); })}>暂停</button>}
        <button
          disabled={!snapshot?.paused}
          title={snapshot?.paused ? undefined : '先暂停再单步'}
          onClick={() => void action.run(async () => { await api.step(runId, 1); await load(); })}>
          单步
        </button>
        <label className="inline">
          倍速
          <select
            value={snapshot?.speed ?? 1}
            onChange={event => void action.run(async () => {
              await api.speed(runId, Number(event.target.value));
              await load();
            })}>
            {SPEEDS.map(speed => <option key={speed} value={speed}>{speed}×</option>)}
          </select>
        </label>
      </div>
      {action.error && <p role="alert">{action.error}</p>}
    </div> : <div className="panel">
      <div className="sectionTitle">
        <h2>时钟</h2>
        <span className="muted">
          {snapshot ? `仿真 ${snapshot.elapsedSeconds.toFixed(1)} 秒 · ${snapshot.simTime.slice(11, 19)}` : '读取中…'}
        </span>
      </div>
      <p className="muted">这是巡视视图：只能看点位与注入故障，时钟与写入仍归实例归属者。</p>
    </div>}

    <TrendPanel tags={tags} history={history} />

    <div className="panel">
      <div className="sectionTitle"><h2>点位</h2>
        <button className="plain" onClick={() => void load()}>刷新</button>
      </div>
      {error && <p role="alert">{error}</p>}
      {!snapshot ? <p className="muted">正在读取…</p> : components.length === 0
        ? <p className="empty">这个场景没有点位。</p>
        : components.map(component => {
          const list = byComponent.get(component.id) ?? [];
          if (!list.length) return null;
          return <div key={component.id} className="tagGroup">
            <h3>{component.displayName}<small className="muted"> {component.id}</small></h3>
            <table className="tags">
              <thead><tr><th>点位</th><th>当前值</th><th>质量</th><th>操作</th></tr></thead>
              <tbody>
                {list.map(tag =>
                  <TagRow key={tag.tagName} tag={tag} api={api} runId={runId} canWrite={canControl} />)}
              </tbody>
            </table>
          </div>;
        })}
    </div>
  </div>;
}
