import { useEffect, useMemo, useState } from 'react';
import type { SnapshotTag } from '../../lib/api';

/** 一次采样：仿真时刻与各点位当时的值。 */
export type TrendSample = { elapsed: number; values: Map<string, number> };

const WIDTH = 720;
const HEIGHT = 220;
const PADDING = { left: 56, right: 16, top: 14, bottom: 26 };

function keyOf(tag: SnapshotTag) {
  return tag.componentId + '.' + tag.tagName;
}

/** 把一个数值序列画成折线。 */
function polyline(points: { x: number; y: number }[]) {
  return points.map(point => `${point.x.toFixed(1)},${point.y.toFixed(1)}`).join(' ');
}

/**
 * 趋势曲线：横轴是仿真时刻，纵轴是工程值。
 *
 * 数据来自快照轮询，浏览器自己留一个环形缓冲。曲线按仿真时间而不是墙钟画：
 * 暂停、单步、调速时，横轴的推进与学生程序看到的数据才对得上。
 */
export function TrendPanel({ tags, history }: { tags: SnapshotTag[]; history: TrendSample[] }) {
  const measurable = useMemo(() => tags.filter(tag => tag.semantic === 'Measurement'), [tags]);
  const [selected, setSelected] = useState<string[]>([]);

  // 默认展示第一个测量点位；教师再自己勾选。
  useEffect(() => {
    if (!selected.length && measurable.length) setSelected([keyOf(measurable[0])]);
  }, [measurable, selected.length]);

  if (!measurable.length || history.length < 2) return null;

  const chosen = measurable.filter(tag => selected.includes(keyOf(tag)));
  if (!chosen.length) return null;

  const series = chosen.map(tag => {
    const key = keyOf(tag);
    const points = history
      .filter(sample => sample.values.has(key))
      .map(sample => ({ elapsed: sample.elapsed, value: sample.values.get(key)! }));
    return { tag, key, points };
  }).filter(item => item.points.length > 1);

  if (!series.length) return null;

  const xMin = history[0].elapsed;
  const xMax = history[history.length - 1].elapsed || xMin + 1;
  const values = series.flatMap(item => item.points.map(point => point.value));
  const rawMin = Math.min(...values);
  const rawMax = Math.max(...values);
  // 数值几乎恒定时（温室稳态就是如此），跨度趋近于零，
  // 直接拿来定纵轴会把曲线压成一条贴底的直线。给一个可读的最小跨度。
  const span = rawMax - rawMin > 1e-6 ? rawMax - rawMin : Math.max(Math.abs(rawMax), 1);
  const yMin = rawMin - span * 0.1;
  const yMax = rawMax + span * 0.1;
  // 刻度小数位跟着跨度走，跨度小的时候多给两位。
  const decimals = span >= 100 ? 0 : span >= 10 ? 1 : 2;

  const plotWidth = WIDTH - PADDING.left - PADDING.right;
  const plotHeight = HEIGHT - PADDING.top - PADDING.bottom;
  const x = (elapsed: number) => PADDING.left + (elapsed - xMin) / (xMax - xMin || 1) * plotWidth;
  const y = (value: number) => PADDING.top + (yMax - value) / (yMax - yMin || 1) * plotHeight;

  const latest = history[history.length - 1];

  return <section className="panel">
    <div className="panel-head">
      <h3 className="panel-title">趋势</h3>
      <span className="sub">
        仿真 {xMin.toFixed(0)}~{xMax.toFixed(0)} 秒 · {history.length} 个采样点
      </span>
    </div>

    <div className="panel-body">
      <div className="chips">
        {measurable.map(tag => {
          const key = keyOf(tag);
          const on = selected.includes(key);
          return <button key={key} type="button"
            className={'chip-btn' + (on ? ' active' : '')}
            aria-pressed={on}
            onClick={() => setSelected(previous => on
              ? previous.filter(item => item !== key)
              : [...previous, key])}>
            {tag.componentId}.{tag.displayName}
          </button>;
        })}
      </div>
    </div>

    <div className="panel-body">
    <svg className="trend" viewBox={`0 0 ${WIDTH} ${HEIGHT}`} role="img"
      aria-label={`趋势曲线，${chosen.map(tag => tag.displayName).join('、')}`}>
      {[0, 0.25, 0.5, 0.75, 1].map(ratio => {
        const value = yMax - ratio * (yMax - yMin);
        const yy = PADDING.top + ratio * plotHeight;
        return <g key={ratio}>
          <line x1={PADDING.left} x2={WIDTH - PADDING.right} y1={yy} y2={yy} className="grid" />
          <text x={PADDING.left - 8} y={yy + 4} className="axis" textAnchor="end">
            {value.toFixed(decimals)}
          </text>
        </g>;
      })}
      <line x1={PADDING.left} x2={WIDTH - PADDING.right}
        y1={PADDING.top + plotHeight} y2={PADDING.top + plotHeight} className="grid" />
      <text x={PADDING.left} y={HEIGHT - 8} className="axis" textAnchor="start">{xMin.toFixed(0)} 秒</text>
      <text x={WIDTH - PADDING.right} y={HEIGHT - 8} className="axis" textAnchor="end">{xMax.toFixed(0)} 秒</text>

      {series.map(item => <polyline key={item.key} className="line"
        points={polyline(item.points.map(point => ({
          x: x(point.elapsed), y: y(point.value),
        })))} />)}
    </svg>

    <div className="legend">
      {series.map(item => {
        const point = item.points[item.points.length - 1];
        const quality = tags.find(tag => keyOf(tag) === item.key)?.quality;
        return <span className="legend-item" key={item.key}>
          <b>{item.tag.displayName}</b>
          {point.value.toFixed(decimals)} {item.tag.unit}
          {quality && quality !== 'Good' && <span className={'badge ' + (quality === 'Bad' ? 'bad' : 'warn')}>{quality}</span>}
        </span>;
      })}
      <span className="legend-note">当前仿真时刻 {latest.elapsed.toFixed(1)} 秒</span>
    </div>
    </div>
  </section>;
}
