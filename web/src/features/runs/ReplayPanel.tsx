import { useCallback, useEffect, useMemo, useRef, useState, type KeyboardEvent, type PointerEvent } from 'react';
import { useAuth } from '../../app/auth';
import { useLoad } from '../../components/common/feedback';
import { Badge, GaugeCard, Panel } from '../../components/common/ui';
import type { Api, Fault, HistoryFrame, RunHistory } from '../../lib/api';

type Tone = 'ok' | 'warn' | 'bad' | 'muted';

const FAULT_NAME: Record<string, string> = {
  offline: '断线', stuck: '卡滞', drift: '漂移', noise: '噪声',
};

const FILTERS: { id: 'all' | 'sensor' | 'actuator' | 'abnormal'; label: string }[] = [
  { id: 'all', label: '全部' },
  { id: 'sensor', label: '传感器' },
  { id: 'actuator', label: '执行器' },
  { id: 'abnormal', label: '异常' },
];

type FrameTag = { componentId: string; tagName: string; displayName: string; unit: string; semantic: string; min: number; max: number };

/** 点位静态信息（显示名、单位、量程、语义）。历史帧只有值与质量，这些从当前快照取。 */
type TagMeta = { tag: FrameTag };

function simClock(simTime: string) {
  const time = new Date(simTime);
  if (Number.isNaN(time.getTime())) return '—';
  const pad = (n: number) => String(n).padStart(2, '0');
  return pad(time.getHours()) + ':' + pad(time.getMinutes()) + ':' + pad(time.getSeconds());
}

function formatNumber(value: number | undefined, digits = 2) {
  if (value === undefined || !Number.isFinite(value)) return '—';
  return Math.abs(value) >= 100 ? value.toFixed(0) : value.toFixed(digits);
}

function qualityOf(frame: HistoryFrame, key: string) {
  return frame.qualities[key] ?? 'Uncertain';
}

function qualityPill(quality: string) {
  const tone = quality === 'Good' ? 'good' : quality === 'Bad' ? 'bad' : 'unready';
  const text = quality === 'Good' ? '好' : quality === 'Bad' ? '坏' : '未就绪';
  return <span className={'q-pill ' + tone}><i />{text}</span>;
}

/** 回放用的历史数据：进标签页时取一次，之后每推进一个仿真秒刷新一次（暂停时不取）。 */
function useHistory(api: Api, runId: string) {
  const [history, setHistory] = useState<RunHistory>();
  const [error, setError] = useState('');
  const tick = useRef(0);

  const load = useCallback(async () => {
    try {
      const next = await api.history(runId);
      setHistory(next);
      setError('');
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '读取历史失败。');
    }
  }, [api, runId]);

  useEffect(() => { void load(); }, [load]);

  // 轮询：演示中实例照常推进，历史也跟着长。每 1.5 秒取一次即可（帧本身按整秒记）。
  useEffect(() => {
    const timer = window.setInterval(() => { void load(); }, 1500);
    return () => window.clearInterval(timer);
  }, [load]);

  return { history, error, reload: () => { tick.current += 1; void load(); } };
}

/** 回放时刻的设备状态卡：一个组件一张卡，测量与状态点用量程卡展示。 */
function DeviceCard({ componentId, title, tags, frame, faults }: {
  componentId: string; title: string;
  tags: TagMeta[]; frame: HistoryFrame; faults: Fault[];
}) {
  const readings = tags.filter(item => item.tag.semantic === 'Measurement' || item.tag.semantic === 'Status');
  if (!readings.length) return <article className="dev-card tone-muted">
    <div className="dev-card-head"><b className="dev-card-title">{title}</b><span className="badge muted">无读数</span></div>
    <div className="dev-card-body"><p className="sub">这台设备在历史帧里没有可回放的读数。</p></div>
  </article>;

  const measurements = readings.filter(item => item.tag.semantic === 'Measurement');
  const qualities = measurements.map(item => qualityOf(frame, componentId + '.' + item.tag.tagName));
  const anyBad = qualities.some(quality => quality === 'Bad');
  const allUnready = qualities.length > 0 && qualities.every(quality => quality !== 'Good');
  const activeFault = faults.find(fault => fault.componentId === componentId);

  let tone: Tone = 'ok';
  let toneLabel = '在线';
  if (activeFault) {
    tone = activeFault.kind === 'offline' ? 'bad' : 'warn';
    toneLabel = activeFault.kind === 'offline' ? '离线' : '故障 · ' + (FAULT_NAME[activeFault.kind] ?? activeFault.kind);
  } else if (anyBad) {
    tone = 'bad';
    toneLabel = '数据异常';
  } else if (allUnready) {
    tone = 'muted';
    toneLabel = '未就绪';
  }

  return <article className={'dev-card tone-' + tone}>
    <div className="dev-card-head">
      <div className="dev-card-id">
        <b className="dev-card-title">{title}</b>
        <span className="dev-card-meta mono">{componentId}</span>
      </div>
      <Badge tone={tone}><i className="dot" />{toneLabel}</Badge>
    </div>
    <div className="dev-card-body">
      {readings.map(item => {
        const key = componentId + '.' + item.tag.tagName;
        const value = frame.values[key];
        const quality = item.tag.semantic === 'Status' ? 'Good' : qualityOf(frame, key);
        const unit = item.tag.unit;
        const flags = <>
          {quality !== 'Good' && qualityPill(quality)}
        </>;
        const reading = unit === '' && item.tag.semantic === 'Status'
          ? (value === undefined ? '—' : formatNumber(value, 0))
          : formatNumber(value, 2);
        return <GaugeCard key={key}
          label={item.tag.displayName || item.tag.tagName}
          value={reading}
          unit={unit}
          min={Number.isFinite(item.tag.min) ? item.tag.min : undefined}
          max={Number.isFinite(item.tag.max) ? item.tag.max : undefined}
          quality={quality}
          flags={flags} />;
      })}
    </div>
    <div className="dev-card-foot">
      <span className="sub mono">历史帧 t={frame.t} s · {simClock(frame.simTime)}</span>
    </div>
  </article>;
}

/** 回放曲线：所选序列在同一时间窗口里的折线，竖线标出回放时刻。 */
function ReplayChart({ frames, first, last, series, cursorIndex, onSeek }: {
  frames: HistoryFrame[]; first: number; last: number;
  series: { key: string; label: string; unit: string; color: string; values: (number | null)[] }[];
  cursorIndex: number; onSeek: (index: number) => void;
}) {
  const WIDTH = 760;
  const HEIGHT = 260;
  const PAD = { left: 56, right: 56, top: 14, bottom: 28 };
  const plotW = WIDTH - PAD.left - PAD.right;
  const plotH = HEIGHT - PAD.top - PAD.bottom;
  const spanX = Math.max(1, last - first);

  // 用两种单位的两套纵轴：第一条曲线的单位走左轴，其余单位走右轴（只放一组）。
  const units = series.map(item => item.unit);
  const leftUnit = units[0] ?? '';
  const rightUnit = units.find(unit => unit !== leftUnit);
  const extents = (pick: (item: typeof series[number]) => boolean) => {
    const values = series.filter(pick).flatMap(item => item.values).filter((value): value is number => value !== null && Number.isFinite(value));
    if (!values.length) return null;
    const lo = Math.min(...values);
    const hi = Math.max(...values);
    if (hi === lo) return [lo - 1, hi + 1] as [number, number];
    const pad = (hi - lo) * 0.08;
    return [lo - pad, hi + pad] as [number, number];
  };
  const leftRange = extents(item => item.unit === leftUnit);
  const rightRange = rightUnit ? extents(item => item.unit === rightUnit) : null;

  const xOf = (t: number) => PAD.left + ((t - first) / spanX) * plotW;
  const yOf = (value: number, range: [number, number]) => PAD.top + ((range[1] - value) / (range[1] - range[0] || 1)) * plotH;
  const rangeOf = (unit: string) => (unit === leftUnit ? leftRange : rightRange);

  const idx = Math.max(0, Math.min(frames.length - 1, cursorIndex));
  const cursorX = PAD.left + (frames.length > 1 ? (idx / (frames.length - 1)) * plotW : 0);

  function seek(event: PointerEvent<SVGSVGElement>) {
    const box = event.currentTarget.getBoundingClientRect();
    const ratio = Math.max(0, Math.min(1, (event.clientX - box.left - PAD.left * (box.width / WIDTH)) / (plotW * (box.width / WIDTH))));
    onSeek(Math.round(ratio * (frames.length - 1)));
  }

  return <svg className="trend" viewBox={`0 0 ${WIDTH} ${HEIGHT}`} role="img"
    aria-label="回放曲线" onPointerDown={seek}>
    {leftRange && [0, 0.5, 1].map(ratio => {
      const value = leftRange[1] - ratio * (leftRange[1] - leftRange[0]);
      const y = PAD.top + ratio * plotH;
      return <g key={'l' + ratio}>
        <line x1={PAD.left} x2={WIDTH - PAD.right} y1={y} y2={y} className="grid" />
        <text x={PAD.left - 8} y={y + 4} className="axis" textAnchor="end">{value.toFixed(1)}</text>
        {rightRange && <text x={WIDTH - PAD.right + 8} y={y + 4} className="axis" textAnchor="start">
          {(rightRange[1] - ratio * (rightRange[1] - rightRange[0])).toFixed(1)}
        </text>}
      </g>;
    })}
    <text x={PAD.left} y={HEIGHT - 8} className="axis" textAnchor="start">{first} 秒</text>
    <text x={WIDTH - PAD.right} y={HEIGHT - 8} className="axis" textAnchor="end">{last} 秒</text>

    {series.map(item => {
      const range = rangeOf(item.unit);
      if (!range) return null;
      const points = item.values.map((value, i) => value === null ? null : `${xOf(frames[i].t).toFixed(1)},${yOf(value, range).toFixed(1)}`)
        .filter((point): point is string => point !== null);
      if (points.length < 2) return null;
      return <polyline key={item.key} className="line" style={{ stroke: item.color }}
        points={points.join(' ')} fill="none" />;
    })}

    <line x1={cursorX} x2={cursorX} y1={PAD.top} y2={PAD.top + plotH}
      stroke="var(--signal)" strokeWidth={1} />
    {series.map(item => {
      const range = rangeOf(item.unit);
      const value = item.values[idx];
      if (!range || value === null || !Number.isFinite(value)) return null;
      return <circle key={'d' + item.key} cx={cursorX} cy={yOf(value, range)} r={4} fill={item.color}
        stroke="var(--surface)" strokeWidth={2} />;
    })}
  </svg>;
}

/** 状态重放：按服务端保留的历史帧回看设备与场景状态。只读，不改时钟与实时状态。 */
export function ReplayPanel({ api, runId }: { api: Api; runId: string }) {
  const { user } = useAuth();
  const isTeacher = user?.role === 'Teacher' || user?.role === 'Admin';
  const { history, error } = useHistory(api, runId);
  // 故障真值只给教师与管理员：学生调 /faults 会 403，按「没有可见规则」处理，不报错。
  const faults = useLoad(() => isTeacher ? api.runFaults(runId) : Promise.resolve([] as Fault[]));
  const snapshot = useLoad(() => api.snapshot(runId)).data;
  // 传感器 / 执行器的分类来自设备类型元数据（category 字段），不按点位语义猜。
  const deviceTypes = useLoad(() => api.deviceTypes()).data;

  const [cursor, setCursor] = useState<number | undefined>();
  const [playing, setPlaying] = useState(false);
  const [speed, setSpeed] = useState(1);
  const [filter, setFilter] = useState<'all' | 'sensor' | 'actuator' | 'abnormal'>('all');
  const [selected, setSelected] = useState<Record<string, boolean>>({});

  const frames = useMemo(() => history?.frames ?? [], [history]);

  // 回放时刻：默认跟到最新一帧；用户拖动后停在所选位置。
  useEffect(() => {
    if (!frames.length) {
      setCursor(undefined);
      return;
    }
    setCursor(previous => previous === undefined ? frames.length - 1 : Math.min(previous, frames.length - 1));
  }, [frames.length]);

  // 播放：每帧用 requestAnimationFrame 推进 speed 个仿真秒，到最新一帧就停。
  useEffect(() => {
    if (!playing || !frames.length) return;
    let raf = 0;
    let last = performance.now();
    const step = (now: number) => {
      const dt = Math.min(0.4, (now - last) / 1000);
      last = now;
      setCursor(previous => {
        const from = previous ?? frames.length - 1;
        const next = from + dt * speed * 4;
        if (next >= frames.length - 1) {
          setPlaying(false);
          return frames.length - 1;
        }
        return next;
      });
      raf = requestAnimationFrame(step);
    };
    raf = requestAnimationFrame(step);
    return () => cancelAnimationFrame(raf);
  }, [playing, speed, frames.length]);

  const index = cursor === undefined ? 0 : Math.max(0, Math.min(frames.length - 1, Math.round(cursor)));
  const frame = frames[index];
  const first = frames[0]?.t ?? 0;
  const last = frames[frames.length - 1]?.t ?? 0;

  // 点位静态信息：显示名、单位、量程、语义。历史帧只存值与质量，这些从当前快照取。
  const tagsByComponent = useMemo(() => {
    const result = new Map<string, TagMeta[]>();
    for (const tag of snapshot?.tags ?? []) {
      const list = result.get(tag.componentId) ?? [];
      list.push({
        tag: {
          componentId: tag.componentId, tagName: tag.tagName, displayName: tag.displayName,
          unit: tag.unit, semantic: tag.semantic, min: tag.min, max: tag.max,
        },
      });
      result.set(tag.componentId, list);
    }
    return result;
  }, [snapshot]);

  const componentTitle = useMemo(() => {
    const names = new Map<string, string>();
    for (const component of snapshot?.components ?? []) names.set(component.id, component.displayName);
    return (id: string) => names.get(id) ?? id;
  }, [snapshot]);

  // 组件 Id → 设备类型（快照的 components 给出）→ 分类（设备类型元数据给出）。
  const componentCategory = useMemo(() => {
    const typeOf = new Map((snapshot?.components ?? []).map(component => [component.id, component.type]));
    const categoryOf = new Map((deviceTypes ?? []).map(type => [type.type, type.category]));
    return (componentId: string) => {
      const type = typeOf.get(componentId);
      return type ? categoryOf.get(type) ?? '' : '';
    };
  }, [snapshot, deviceTypes]);

  const isSensor = useCallback((componentId: string) => {
    const category = componentCategory(componentId);
    return category === '传感器' || category === 'Sensor';
  }, [componentCategory]);

  const isProcess = useCallback((componentId: string) => {
    const category = componentCategory(componentId);
    return category === '过程' || category === 'Process';
  }, [componentCategory]);

  const faultsAtFrame = useMemo(() => {
    if (!frame) return [];
    return (faults.data ?? []).filter(fault => frame.t >= fault.startSeconds && frame.t < fault.endSeconds);
  }, [faults.data, frame]);

  const spans = useMemo(() => {
    if (!frames.length) return [];
    return (faults.data ?? []).filter(fault => fault.startSeconds <= last && fault.endSeconds > first)
      .map(fault => {
        const a = Math.max(first, fault.startSeconds);
        const b = Math.min(last, fault.endSeconds);
        return { fault, left: ((a - first) / Math.max(1, last - first)) * 100, width: Math.max(1.2, ((Math.min(last, b) - a) / Math.max(1, last - first)) * 100) };
      });
  }, [faults.data, frames.length, first, last]);

  // 曲线序列：每个测量点一条；默认选第一个单位的至多 3 条。
  const seriesDefs = useMemo(() => {
    const all: { key: string; label: string; unit: string; group: string }[] = [];
    for (const [componentId, list] of tagsByComponent) {
      for (const item of list) {
        if (item.tag.semantic !== 'Measurement') continue;
        const group = isProcess(componentId) ? '过程量' : '设备测量';
        all.push({
          key: componentId + '.' + item.tag.tagName,
          label: componentTitle(componentId) + ' · ' + (item.tag.displayName || item.tag.tagName),
          unit: item.tag.unit, group,
        });
      }
    }
    return all;
  }, [tagsByComponent, componentTitle, isProcess]);

  // 默认选前 3 条，至多两套单位——与原型一致，避免一上来满屏曲线。
  useEffect(() => {
    if (Object.keys(selected).length || !seriesDefs.length) return;
    const picked: string[] = [];
    const units: string[] = [];
    for (const item of seriesDefs) {
      if (picked.length >= 3) break;
      if (!units.includes(item.unit)) {
        if (units.length >= 2) continue;
        units.push(item.unit);
      }
      picked.push(item.key);
    }
    setSelected(Object.fromEntries(picked.map(key => [key, true])));
  }, [seriesDefs, selected]);

  const palette = ['#3cc7c1', '#e3a33f', '#8f95f5', '#5aa6f0', '#58c27a', '#e2685f', '#93a3b8', '#d77fb2'];
  const chosen = seriesDefs.filter(item => selected[item.key]);
  const series = chosen.map((item, i) => ({
    key: item.key, label: item.label, unit: item.unit, color: palette[i % palette.length],
    values: frames.map(f => {
      const quality = qualityOf(f, item.key);
      return quality === 'Good' ? (f.values[item.key] ?? null) : null;
    }),
  }));

  const tones = useMemo(() => {
    const map = new Map<string, Tone>();
    const componentIds = new Set<string>();
    for (const item of tagsByComponent.keys()) componentIds.add(item);
    for (const key of Object.keys(frame?.values ?? {})) componentIds.add(key.split('.')[0]);
    for (const componentId of componentIds) {
      const list = tagsByComponent.get(componentId) ?? [];
      const measures = list.filter(item => item.tag.semantic === 'Measurement');
      const quals = measures.map(item => qualityOf(frame!, componentId + '.' + item.tag.tagName));
      const active = faultsAtFrame.find(fault => fault.componentId === componentId);
      if (active) map.set(componentId, active.kind === 'offline' ? 'bad' : 'warn');
      else if (quals.some(quality => quality === 'Bad')) map.set(componentId, 'bad');
      else if (quals.length && quals.every(quality => quality !== 'Good')) map.set(componentId, 'muted');
      else map.set(componentId, 'ok');
    }
    return map;
  }, [frame, faultsAtFrame, tagsByComponent]);

  const counts = useMemo(() => {
    const result = { all: 0, sensor: 0, actuator: 0, abnormal: 0 };
    for (const [componentId, tone] of tones) {
      result.all += 1;
      if (isSensor(componentId)) result.sensor += 1;
      else result.actuator += 1;
      if (tone === 'bad' || tone === 'warn' || tone === 'muted') result.abnormal += 1;
    }
    return result;
  }, [tones, tagsByComponent]);

  function seekTo(next: number) {
    setPlaying(false);
    setCursor(Math.max(0, Math.min(frames.length - 1, next)));
  }

  function onTimelineKey(event: KeyboardEvent<HTMLDivElement>) {
    if (event.key === 'ArrowLeft') { event.preventDefault(); seekTo(index - 1); }
    else if (event.key === 'ArrowRight') { event.preventDefault(); seekTo(index + 1); }
    else if (event.key === ' ') { event.preventDefault(); togglePlay(); }
  }

  function togglePlay() {
    if (!frames.length) return;
    setCursor(previous => {
      const current = previous ?? frames.length - 1;
      return current >= frames.length - 1 ? 0 : current;
    });
    setPlaying(value => !value);
  }

  function onTimelinePointer(event: PointerEvent<HTMLDivElement>) {
    const box = event.currentTarget.getBoundingClientRect();
    const ratio = Math.max(0, Math.min(1, (event.clientX - box.left) / box.width));
    const next = Math.round(ratio * (frames.length - 1));
    if (event.type === 'pointerdown') {
      event.currentTarget.setPointerCapture(event.pointerId);
      seekTo(next);
    } else if (event.buttons > 0) {
      seekTo(next);
    }
  }

  const stateText = history?.state === 'Running' ? '运行中，时钟每推进 1 秒记录一帧'
    : history?.state === 'Paused' ? '已暂停，继续时钟后才会产生新记录'
      : '已停止，不再产生新记录';
  const [exporting, setExporting] = useState(false);

  function exportCsv() {
    setExporting(true);
    void api.historyCsv(runId)
      .then(blob => {
        const link = document.createElement('a');
        const now = new Date();
        const stamp = `${now.getFullYear()}${String(now.getMonth() + 1).padStart(2, '0')}${String(now.getDate()).padStart(2, '0')}`;
        link.href = URL.createObjectURL(blob);
        link.download = `history-${runId}-${stamp}.csv`;
        link.click();
        URL.revokeObjectURL(link.href);
      })
      .catch(() => { /* 导出失败时不打断回放，按钮恢复可点 */ })
      .finally(() => setExporting(false));
  }

  if (error) return <div className="callout bad" role="alert">{error}</div>;
  if (!history || !frames.length) return <Panel title="回放时间轴">
    <div className="empty">
      <div className="empty-title">还没有可回放的历史</div>
      <div className="empty-sub">
        实例每推进 1 个仿真秒记录一帧（各设备点位读数与质量），最多保留最近
        {(history?.capacitySeconds ?? 1800) / 60} 分钟。当前已记录 {frames.length} 帧 · {stateText}。
      </div>
      <div className="empty-act"><span className="sub">回放只读取历史帧，不会修改实例时钟、控制量或故障规则。</span></div>
    </div>
  </Panel>;

  const latest = frames[frames.length - 1];
  const faultRules = faults.data ?? [];
  const progress = frames.length > 1 ? (index / (frames.length - 1)) * 100 : 100;
  const visibleComponents = [...new Set([
    ...Object.keys(frame.values).map(key => key.split('.')[0]),
    ...tagsByComponent.keys(),
  ])].sort((a, b) => a.localeCompare(b));
  const shownComponents = visibleComponents.filter(componentId => {
    const tone = tones.get(componentId) ?? 'ok';
    if (filter === 'abnormal') return tone === 'bad' || tone === 'warn' || tone === 'muted';
    if (filter === 'sensor') return isSensor(componentId);
    if (filter === 'actuator') return !isSensor(componentId) && !isProcess(componentId);
    return true;
  });

  return <div className="od-stack" style={{ '--od-gap': '16px' } as React.CSSProperties}>
    <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">回放时间轴</h3>
        <div className="panel-tools">
          <span className="sub">已记录 {frames.length} 帧 · 仿真 {first} – {last} s（{simClock(frames[0].simTime)} – {simClock(latest.simTime)}）</span>
          <button className="btn ghost" type="button" disabled={exporting} onClick={() => void exportCsv()}>
            {exporting ? '导出中…' : '导出 CSV'}
          </button>
        </div>
      </div>
      <div className="panel-body od-stack" style={{ '--od-gap': '12px' } as React.CSSProperties}>
        <div className="rp-head">
          <div className="rp-now">
            <span className="rp-k">回放时刻</span>
            <b className="rp-clock mono">{simClock(frame.simTime)}</b>
            <span className="rp-sec mono">仿真 {frame.t} s</span>
          </div>
          <div className="rp-live">
            <span className="rp-k">最新记录</span>
            <b className="mono">{simClock(latest.simTime)} · {latest.t} s</b>
          </div>
        </div>

        <div className="rp-tl" role="slider" tabIndex={0} aria-label="回放时间轴"
          aria-valuemin={first} aria-valuemax={last} aria-valuenow={frame.t}
          aria-valuetext={simClock(frame.simTime) + '，仿真 ' + frame.t + ' 秒'}
          onKeyDown={onTimelineKey} onPointerDown={onTimelinePointer} onPointerMove={onTimelinePointer}>
          <div className="rp-tl-rail" />
          <div className="rp-tl-fill" style={{ width: progress.toFixed(2) + '%' }} />
          <div className="rp-tl-spans">
            {spans.map(({ fault, left, width }, i) => <span key={fault.componentId + fault.tagName + fault.kind + fault.startSeconds + i}
              className={fault.kind === 'offline' ? 'rp-span is-bad' : 'rp-span'}
              style={{ left: left.toFixed(2) + '%', width: Math.min(100 - left, width).toFixed(2) + '%' }}
              title={`${FAULT_NAME[fault.kind] ?? fault.kind} · ${fault.componentId}.${fault.tagName} · ${fault.startSeconds}–${fault.endSeconds >= 1e12 ? '不自动恢复' : fault.endSeconds + ' s'}`} />)}
          </div>
          <div className="rp-tl-thumb" style={{ left: progress.toFixed(2) + '%' }} />
        </div>
        <div className="rp-ends mono">
          <span>{simClock(frames[0].simTime)} · {first} s</span>
          <span>{simClock(latest.simTime)} · {last} s</span>
        </div>

        <div className="rp-ctl">
          <div className="rp-btns">
            <button type="button" className="btn ghost sm" onClick={() => seekTo(0)} title="回到最早一帧">起始</button>
            <button type="button" className="btn ghost sm" onClick={() => seekTo(index - 1)} title="后退 1 个仿真秒">−1 s</button>
            <button type="button" className="btn primary sm rp-play" onClick={togglePlay}
              aria-pressed={playing}>{playing ? '暂停回放' : '播放回放'}</button>
            <button type="button" className="btn ghost sm" onClick={() => seekTo(index + 1)} title="前进 1 个仿真秒">+1 s</button>
            <button type="button" className="btn ghost sm" onClick={() => seekTo(frames.length - 1)} title="跳到最新记录">最新</button>
          </div>
          <div className="rp-aux">
            <span className="rp-k">回放倍速</span>
            <div className="seg" role="group" aria-label="回放倍速">
              {[1, 2, 4].map(item => <button key={item} type="button"
                className={'seg-btn' + (item === speed ? ' active' : '')}
                aria-pressed={item === speed} onClick={() => setSpeed(item)}>×{item}</button>)}
            </div>
          </div>
        </div>

        <div className="rp-faults">
          <span className="rp-k">该时刻生效的故障规则</span>
          {faultsAtFrame.length > 0 ? faultsAtFrame.map((fault, i) => <span key={fault.componentId + fault.tagName + fault.kind + i}
            className={'fx-chip is-static' + (fault.kind === 'offline' ? ' is-bad' : '')}>
            <i className="dot" /><span>{FAULT_NAME[fault.kind] ?? fault.kind} · {componentTitle(fault.componentId)} · {fault.tagName}</span>
          </span>) : <span className="fx-idle"><i className="dot" />{faultRules.length ? '没有生效中的故障' : '当前规则集中没有与回放窗口重叠的故障'}</span>}
        </div>
        <div className="hint">
          时间轴上的色段是故障规则的生效区间（琥珀为卡滞 / 漂移 / 噪声，红色为断线）。拖动时间轴、点击曲线或聚焦时间轴后按 ← → 可逐秒移动；空格播放或暂停。
          回放只读取历史帧，不会改变实例时钟与实时状态。{isTeacher ? '' : '故障真值只对教师与管理员可见，所以你看到的是读数与质量的变化。'}
        </div>
      </div>
    </section>

    <div className="tel-summary">
      <div className="tel-cell"><span className="tel-k">设备总数</span><b className="tel-v mono">{counts.all}</b>
        <span className="tel-sub">{counts.sensor} 传感器 · {counts.actuator} 执行器</span></div>
      <div className="tel-cell"><span className="tel-k">读数正常</span><b className={'tel-v mono ' + (counts.all - counts.abnormal > 0 ? 'is-ok' : 'is-muted')}>{counts.all - counts.abnormal}</b>
        <span className="tel-sub">质量正常、无生效故障</span></div>
      <div className="tel-cell"><span className="tel-k">异常 · 故障</span><b className={'tel-v mono ' + (counts.abnormal > 0 ? 'is-bad' : 'is-muted')}>{counts.abnormal}</b>
        <span className="tel-sub">断线 / 卡滞 / 漂移 / 噪声 / 坏质量</span></div>
      <div className="tel-cell"><span className="tel-k">未就绪</span><b className={'tel-v mono ' + (tones.size && [...tones.values()].includes('muted') ? 'is-warn' : 'is-muted')}>
        {[...tones.values()].filter(tone => tone === 'muted').length}</b>
        <span className="tel-sub">该时刻尚未完成首次采样</span></div>
    </div>

    <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">回放时刻设备状态</h3>
        <div className="panel-tools">
          <div className="seg" role="group" aria-label="设备筛选">
            {FILTERS.map(item => <button key={item.id} type="button"
              className={'seg-btn' + (item.id === filter ? ' active' : '')}
              aria-pressed={item.id === filter} onClick={() => setFilter(item.id)}>
              {item.label} <span className="mono">{counts[item.id]}</span></button>)}
          </div>
        </div>
      </div>
      <div className="panel-body od-stack" style={{ '--od-gap': '12px' } as React.CSSProperties}>
        <div className="tel-grid">
          {shownComponents.map(componentId => <DeviceCard key={componentId} componentId={componentId}
            title={componentTitle(componentId)}
            tags={tagsByComponent.get(componentId) ?? []} frame={frame} faults={faultsAtFrame} />)}
          {shownComponents.length === 0 && <div className="empty sm" style={{ gridColumn: '1/-1' }}>
            <div className="empty-title">该时刻没有符合筛选条件的设备</div>
            <div className="empty-sub">换一个筛选条件，或把回放时刻移到故障发生的时段。</div>
          </div>}
        </div>
        <div className="hint">
          读数、质量取自所选时刻的历史帧，设备状态与下方曲线同步到同一时刻。故障标签按当前故障规则与该时刻匹配；
          历史帧不保存给定值（控制量）的过去值，因此执行器只显示实际输出。
        </div>
      </div>
    </section>

    <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">回放曲线</h3>
        <span className="sub">同一窗口 · 竖线为回放时刻 · 点击曲线跳转</span>
      </div>
      <div className="panel-body od-stack" style={{ '--od-gap': '10px' } as React.CSSProperties}>
        {(['过程量', '设备测量'] as const).map(group => {
          const items = seriesDefs.filter(item => item.group === group);
          if (!items.length) return null;
          return <div className="series-group" key={group}>
            <span className="series-title">{group}</span>
            <div className="chips">
              {items.map(item => <button key={item.key} type="button"
                className={'chip chip-btn' + (selected[item.key] ? ' active' : '')}
                aria-pressed={!!selected[item.key]}
                onClick={() => setSelected(previous => ({ ...previous, [item.key]: !previous[item.key] }))}>
                {item.label}
              </button>)}
            </div>
          </div>;
        })}
        {seriesDefs.length === 0 && <div className="hint">这个实例没有可画曲线的测量点位。</div>}
        <div className="legend">
          {series.map(item => <span className="legend-item" key={item.key}>
            <i className="sw" style={{ background: item.color }} />{item.label}
            {item.unit && <span className="sub">{item.unit}</span>}
          </span>)}
        </div>
        {series.length > 0 && <ReplayChart frames={frames} first={first} last={last} series={series}
          cursorIndex={index} onSeek={next => seekTo(next)} />}
        <div className="hint">
          曲线覆盖当前保留的全部历史帧（最多 {(history.capacitySeconds / 60).toFixed(0)} 分钟，保留 {(history.capacitySeconds)} 秒）；
          传感器读数只在质量为「正常」时连线。在曲线上点击可把回放时刻跳到对应位置。
        </div>
      </div>
    </section>
  </div>;
}
