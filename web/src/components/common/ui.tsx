import type { ReactNode } from 'react';

/**
 * 控制台通用件：状态徽标、面板、标签页、量程卡、开关。
 *
 * 样式取自控制台原型的深色体系（见 styles/components.css），
 * 这里只把原型里的标记换成 React 组件。
 */

export type BadgeTone = 'ok' | 'warn' | 'bad' | 'signal' | 'violet' | 'info' | 'muted';

/** 状态徽标。颜色只表达语义，不单独承载信息。 */
export function Badge({ tone = 'muted', children }: { tone?: BadgeTone; children: ReactNode }) {
  return <span className={'badge ' + tone}>{children}</span>;
}

/** 质量戳：好 / 坏 / 未就绪。 */
export function QualityMark({ quality }: { quality: string }) {
  const tone: BadgeTone = quality === 'Good' ? 'ok' : quality === 'Bad' ? 'bad' : 'warn';
  const text = quality === 'Good' ? '好' : quality === 'Bad' ? '坏' : quality;
  return <Badge tone={tone}>{text}</Badge>;
}

/** 面板：标题行加内容区。 */
export function Panel({ title, tools, children, flush }: {
  title?: ReactNode;
  tools?: ReactNode;
  children: ReactNode;
  flush?: boolean;
}) {
  return <section className="panel">
    {title && <div className="panel-head">
      <h3 className="panel-title">{title}</h3>
      {tools && <div className="panel-tools">{tools}</div>}
    </div>}
    <div className={'panel-body' + (flush ? ' flush' : '')}>{children}</div>
  </section>;
}

/** 标签页。 */
export function Tabs<T extends string>({ tabs, active, onChange }: {
  tabs: { key: T; label: string }[];
  active: T;
  onChange: (key: T) => void;
}) {
  return <div className="tabs" role="tablist">
    {tabs.map(tab => <button
      key={tab.key}
      type="button"
      role="tab"
      aria-selected={tab.key === active}
      className={'tab-btn' + (tab.key === active ? ' active' : '')}
      onClick={() => onChange(tab.key)}>{tab.label}</button>)}
  </div>;
}

/**
 * 量程卡：一个读数，带量程条与指针。
 *
 * 刻度条上的填充表示「在量程里的位置」，指针指当前值。
 * 质量不好时读数变灰——读数还在，但它不可信。
 */
export function GaugeCard({ label, value, unit, min, max, quality, flags }: {
  label: string;
  value: string;
  unit?: string;
  min?: number;
  max?: number;
  quality?: string;
  flags?: ReactNode;
}) {
  const span = max !== undefined && min !== undefined ? max - min : 0;
  const ratio = span > 0 && min !== undefined && max !== undefined
    ? Math.min(1, Math.max(0, (Number(value) - min) / span))
    : null;
  const percent = ratio === null ? null : ratio * 100;
  const state = quality && quality !== 'Good' ? ' is-' + quality.toLowerCase() : '';

  return <div className={'gauge' + state}>
    <div className="gauge-head">
      <span className="gauge-label">{label}</span>
      <span className="gauge-flags">{flags}</span>
    </div>
    <div className="gauge-main">
      <span className="gauge-val mono">{value}</span>
      {unit && <span className="gauge-unit">{unit}</span>}
    </div>
    <div className="gauge-bar" aria-hidden="true">
      <span className="gauge-track">
        {percent !== null && <>
          <span className="gauge-fill" style={{ width: percent.toFixed(1) + '%' }} />
          <span className="gauge-pin" style={{ left: percent.toFixed(1) + '%' }} />
        </>}
      </span>
    </div>
    {min !== undefined && max !== undefined && <div className="gauge-range mono">
      <span>{min}</span><span>{max}</span>
    </div>}
  </div>;
}

/** 开关：一个勾选框加一条轨道。 */
export function Switch({ checked, disabled, onChange, children }: {
  checked: boolean;
  disabled?: boolean;
  onChange: (checked: boolean) => void;
  children: ReactNode;
}) {
  return <label className="switch">
    <input
      type="checkbox"
      checked={checked}
      disabled={disabled}
      onChange={event => onChange(event.target.checked)} />
    <span className="switch-track" />
    <span className="switch-text">{children}</span>
  </label>;
}
