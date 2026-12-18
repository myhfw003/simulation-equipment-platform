import { useEffect, useState } from 'react';
import type { Api, FaultKind, SnapshotTag } from '../../lib/api';
import { SEMANTIC_LABEL, label } from '../../lib/labels';
import { useAuth } from '../../app/auth';
import { useAction, useLoad } from '../../components/common/feedback';
import { GaugeCard, QualityMark } from '../../components/common/ui';
import { TrendPanel, type TrendSample } from './TrendPanel';
import { useRunStream } from './useRunStream';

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
    <span className={'badge ' + (tag.quality === 'Bad' ? 'bad' : 'warn')}>{tag.quality}</span>;

  return <tr>
    <td>
      <b>{tag.displayName}</b>
      <div className="sub mono">{tag.tagName} · {semanticLabel(tag.semantic)}</div>
    </td>
    <td className="mono">{format(tag.value)} {tag.unit}</td>
    <td>{quality}</td>
    <td>
      {writable ? <div className="row-actions">
        <input
          className="input sm-input"
          type="number"
          value={draft}
          step="any"
          min={tag.min}
          max={tag.max}
          placeholder={format(tag.value)}
          onChange={event => setDraft(event.target.value)}
          aria-label={`写入 ${tag.displayName}`} />
        <button className="btn ghost sm" onClick={() => void action.run(write)} disabled={action.pending || !draft}>写入</button>
        {action.error && <span role="alert" className="err-text">{action.error}</span>}
      </div> : <span className="sub">只读</span>}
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

  return <section className="panel">
    <div className="panel-head">
      <h3 className="panel-title">故障注入</h3>
      <span className="sub">教师现场给设备制造故障，学生据此排查</span>
    </div>
    <div className="panel-body">
      <div className="mb-form">
        <label className="field">
          <span className="label">点位</span>
          <select className="select" value={target} onChange={event => setTarget(event.target.value)}>
            <option value="">选择…</option>
            {measurable.map(tag => <option key={tag.componentId + '|' + tag.tagName} value={tag.componentId + '|' + tag.tagName}>
              {tag.componentId}.{tag.tagName}（{tag.displayName}）
            </option>)}
          </select>
        </label>
        <label className="field">
          <span className="label">故障</span>
          <select className="select" value={kind} onChange={event => setKind(event.target.value as FaultKind)}>
            {FAULTS.map(item => <option key={item.kind} value={item.kind}>{item.label}</option>)}
          </select>
        </label>
        <label className="field">
          <span className="label">幅度</span>
          <input className="input" type="number" value={magnitude} step="any"
            disabled={!FAULTS.find(item => item.kind === kind)?.needsMagnitude}
            onChange={event => setMagnitude(event.target.value)} aria-label="故障幅度" />
        </label>
        <label className="field">
          <span className="label">持续（秒）</span>
          <input className="input" type="number" value={duration} step="any"
            onChange={event => setDuration(event.target.value)} aria-label="持续秒数" />
        </label>
      </div>
      <div className="row-actions" style={{ marginTop: 12 }}>
        <button className="btn primary" onClick={() => void action.run(inject)} disabled={action.pending || !target}>注入</button>
        <span className="sub">{FAULTS.find(item => item.kind === kind)?.hint}</span>
      </div>
      {action.error && <div className="err-text" role="alert">{action.error}</div>}
    </div>
  </section>;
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
  const [history, setHistory] = useState<TrendSample[]>([]);

  // 归属关系决定能做什么：写入与时钟归归属者，故障注入教师对任何实例都能做。
  const detail = useLoad(() => api.detail(runId));
  const isOwner = !!detail.data && detail.data.ownerId === user?.userName;
  const isTeacher = user?.role === 'Teacher' || user?.role === 'Admin';
  const canControl = isOwner;
  const canInject = isTeacher || isOwner;

  // 实时数据：走 SignalR，连不上就退回轮询。
  const stream = useRunStream(api, runId);
  const snapshot = stream.snapshot;
  const error = stream.error;

  // 趋势用的采样缓冲：仿真时刻没推进就不重复采（暂停时曲线也不该动）。
  useEffect(() => {
    if (!snapshot) return;
    setHistory(previous => {
      const last = previous[previous.length - 1];
      if (last && last.elapsed === snapshot.elapsedSeconds) return previous;
      const sample: TrendSample = {
        elapsed: snapshot.elapsedSeconds,
        values: new Map(snapshot.tags.map(tag => [tag.componentId + '.' + tag.tagName, tag.value])),
      };
      const grown = [...previous, sample];
      return grown.length > 300 ? grown.slice(grown.length - 300) : grown;
    });
  }, [snapshot]);

  const components = snapshot?.components ?? [];
  const tags = snapshot?.tags ?? [];
  // 量程卡只给测量值：给定值没有「在量程里的位置」这回事。
  const measurements = tags.filter(tag => tag.semantic === 'Measurement');
  const byComponent = new Map<string, SnapshotTag[]>();
  for (const tag of tags) {
    const list = byComponent.get(tag.componentId) ?? [];
    list.push(tag);
    byComponent.set(tag.componentId, list);
  }

  return <div className="od-stack" style={{ '--od-gap': '16px' } as React.CSSProperties}>
    {measurements.length > 0 && <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">读数</h3>
        <span className="sub">{measurements.length} 个测量点</span>
      </div>
      <div className="panel-body">
        <div className="gauge-grid">
          {measurements.map(tag => <GaugeCard
            key={tag.componentId + '.' + tag.tagName}
            label={tag.displayName}
            value={format(tag.value)}
            unit={tag.unit}
            min={tag.min}
            max={tag.max}
            quality={tag.quality}
            flags={tag.quality === 'Good' ? undefined : <QualityMark quality={tag.quality} />} />)}
        </div>
      </div>
    </section>}

    {canInject && <FaultPanel api={api} runId={runId} tags={tags} />}

    {canControl ? <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">时钟控制</h3>
        <span className="sub">
          {snapshot ? `仿真 ${snapshot.elapsedSeconds.toFixed(1)} 秒 · ${snapshot.simTime.slice(11, 19)}` : '读取中…'}
        </span>
      </div>
      <div className="panel-body">
        <div className="row-actions">
          {snapshot?.paused
            ? <button className="btn primary" onClick={() => void action.run(async () => { await api.resume(runId); })}>继续</button>
            : <button className="btn ghost" onClick={() => void action.run(async () => { await api.pause(runId); })}>暂停</button>}
          <button className="btn ghost"
            disabled={!snapshot?.paused}
            title={snapshot?.paused ? undefined : '先暂停再单步'}
            onClick={() => void action.run(async () => { await api.step(runId, 1); })}>
            单步
          </button>
          <label className="inline-field">
            <span className="label">倍速</span>
            <select className="select" value={snapshot?.speed ?? 1}
              onChange={event => void action.run(async () => {
                await api.speed(runId, Number(event.target.value));
              })}>
              {SPEEDS.map(speed => <option key={speed} value={speed}>{speed}×</option>)}
            </select>
          </label>
        </div>
        {action.error && <div className="err-text" role="alert">{action.error}</div>}
      </div>
    </section> : <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">时钟</h3>
        <span className="sub">
          {snapshot ? `仿真 ${snapshot.elapsedSeconds.toFixed(1)} 秒 · ${snapshot.simTime.slice(11, 19)}` : '读取中…'}
        </span>
      </div>
      <div className="panel-body">
        <p className="page-sub">这是巡视视图：只能看点位与注入故障，时钟与写入仍归实例归属者。</p>
      </div>
    </section>}

    <TrendPanel tags={tags} history={history} />

    <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">点位</h3>
        <span className="sub">
          {stream.live ? '实时推送中' : '轮询中'}
          {stream.degraded && '（实时通道未连上：数据每秒刷新一次）'}
        </span>
      </div>
      {error && <div className="callout bad" role="alert">{error}</div>}
      {!snapshot ? <div className="panel-body"><p className="sub">正在读取…</p></div>
        : components.length === 0 ? <div className="panel-body">
          <div className="empty sm">
            <div className="empty-title">这个场景没有点位</div>
          </div>
        </div> : <div className="panel-body">
          {components.map(component => {
            const list = byComponent.get(component.id) ?? [];
            if (!list.length) return null;
            return <div key={component.id} className="scene-section" style={{ marginTop: 10 }}>
              <div className="section-head">
                <h4 className="section-title">{component.displayName}</h4>
                <span className="section-sub mono">{component.id}</span>
              </div>
              <div className="table-wrap">
                <table className="data">
                  <thead><tr><th>点位</th><th>当前值</th><th>质量</th><th>操作</th></tr></thead>
                  <tbody>
                    {list.map(tag =>
                      <TagRow key={tag.tagName} tag={tag} api={api} runId={runId} canWrite={canControl} />)}
                  </tbody>
                </table>
              </div>
            </div>;
          })}
        </div>}
    </section>
  </div>;
}
