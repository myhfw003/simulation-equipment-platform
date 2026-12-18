import { useMemo, useState } from 'react';
import { Link } from 'react-router';
import { useAuth } from '../../app/auth';
import { useLoad } from '../../components/common/feedback';
import { Icon } from '../../components/common/Icon';
import type { DeviceParameter, DeviceType } from '../../lib/api';
import { ACCESS_LABEL, DIRECTION_LABEL, SEMANTIC_LABEL, label } from '../../lib/labels';

// 分类顺序：教学里先讲传感器，再讲执行器，最后是被控的过程。
const CATEGORY_ORDER = ['过程', '传感器', '执行器'];

const CATEGORIES = ['全部', '过程', '传感器', '执行器'];

/** 分类徽标的色调。 */
function categoryTone(category: string): 'signal' | 'violet' | 'muted' {
  if (category === '传感器') return 'signal';
  if (category === '执行器') return 'violet';
  return 'muted';
}

/** 量程文字。上下限为空表示不限。 */
function range(min: number | null, max: number | null, unit: string) {
  const suffix = unit ? ' ' + unit : '';
  if (min === null && max === null) return '不限';
  if (min === null) return `≤ ${max}${suffix}`;
  if (max === null) return `≥ ${min}${suffix}`;
  return `${min} ~ ${max}${suffix}`;
}

/** 参数默认值。数值看数值，枚举与文本看文本——契约已按类型分开。 */
function defaultText(parameter: DeviceParameter) {
  if (parameter.kind === 'number') {
    return parameter.defaultNumber === null
      ? '—'
      : `${parameter.defaultNumber}${parameter.unit ? ' ' + parameter.unit : ''}`;
  }
  return parameter.defaultText ?? '—';
}

/** 量程摘要：优先测量点，其次状态与给定。 */
function rangeSummary(type: DeviceType) {
  const parts: string[] = [];
  for (const semantic of ['Measurement', 'Status', 'Setpoint']) {
    for (const tag of type.tags) {
      if (tag.semantic !== semantic || tag.min === null || tag.max === null) continue;
      if (tag.dataType === 'Bool') continue;
      const text = `${tag.min} … ${tag.max}${tag.unit ? ' ' + tag.unit : ''}`;
      if (!parts.includes(text)) parts.push(text);
    }
    if (parts.length) break;
  }
  return parts.join(' / ');
}

/** 分辨率：第一个数值点位的倍率与单位。 */
function resolutionSummary(type: DeviceType) {
  const hit = type.tags.find(tag =>
    ['Int16', 'UInt16', 'UInt32', 'Int32', 'Float32'].includes(tag.dataType));
  if (!hit) return '—';
  return `${hit.scale}${hit.unit ? ' ' + hit.unit : ''}/LSB`;
}

/** 这类设备能不能承载故障：有语义为「测量」的点位才行。 */
function faultable(type: DeviceType) {
  return type.tags.some(tag => tag.semantic === 'Measurement');
}

/** 一类设备的详情：规格摘要、点位表、参数与端口。 */
function TypeDetail({ type }: { type: DeviceType }) {
  const measurement = faultable(type);
  // 过程底座不是设备：它是被控对象，不占寄存器，也不进点表。
  const isProcess = type.category === '过程';
  return <div className="od-stack" style={{ '--od-gap': '16px' } as React.CSSProperties}>
    <div className="cat-head">
      <span className="comp-ico lg"><Icon name="chip" /></span>
      <div className="cat-head-main">
        <div className="badges">
          <span className={'badge ' + categoryTone(type.category)}>{type.category}</span>
          <span className={'badge ' + (isProcess ? 'muted' : 'ok')}>
            {isProcess ? '不占寄存器' : '可寻址'}
          </span>
          {measurement && <span className="badge warn">可注入故障</span>}
        </div>
        <h3 className="cat-title">{type.displayName}</h3>
        <div className="meta-line sub mono">
          型号 {type.model || '—'} · 厂商 {type.manufacturer || '—'} · 类型键 {type.type}
          {type.shortName ? ` · 组件前缀 ${type.shortName}` : ''}
        </div>
      </div>
    </div>

    <div className="spec-strip" role="group" aria-label="设备规格摘要">
      <div className="spec-cell">
        <span className="spec-k">类别</span>
        <span className="spec-v">{type.category}</span>
      </div>
      <div className="spec-cell">
        <span className="spec-k">量程</span>
        <span className="spec-v mono">{rangeSummary(type) || '—'}</span>
      </div>
      <div className="spec-cell">
        <span className="spec-k">分辨率</span>
        <span className="spec-v mono">{resolutionSummary(type)}</span>
      </div>
      <div className="spec-cell">
        <span className="spec-k">通信接口</span>
        <span className="spec-v">{isProcess ? '仅仿真内部' : 'Modbus TCP · MQTT'}</span>
      </div>
      <div className="spec-cell">
        <span className="spec-k">故障注入</span>
        <span className="spec-v">{measurement ? '断线 / 卡滞 / 漂移 / 噪声' : '不支持'}</span>
      </div>
    </div>

    {isProcess ? <div className="callout info">
      <b>过程底座：</b>它是场景里的被控对象，不是设备——不占寄存器、不进点表，
      设备按端子表接到它的端口上。参数是过程本身的参数（热容、保温等）。
    </div> : <div className="callout info">
      <b>默认占位：</b>地址不写死，开实例时由分配器按场景清单顺序连续排好，从 40001 起。
      {measurement && ' 只有语义为「测量」的可寻址点位可以承载故障（断线 / 卡滞 / 漂移 / 噪声）。'}
    </div>}

    <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">点位表</h3>
        <span className="sub">{type.tags.length} 个点位</span>
      </div>
      <div className="panel-body flush">
        {type.tags.length === 0 ? <div className="hint" style={{ padding: 16 }}>
          这类设备没有点位。
        </div> : <div className="table-wrap">
          <table className="data">
            <thead><tr>
              <th>点位</th><th>数据类型</th><th>单位 / 倍率</th><th>读写</th><th>语义</th><th>量程</th>
            </tr></thead>
            <tbody>
              {type.tags.map(tag => <tr key={tag.name}>
                <td><b>{tag.displayName}</b><div className="sub mono">{tag.name}</div></td>
                <td className="mono">{tag.dataType}</td>
                <td className="mono">
                  {tag.unit || '—'}
                  {tag.scale !== 1 && <span className="sub"> ×{tag.scale}</span>}
                </td>
                <td>{label(ACCESS_LABEL, tag.access)}</td>
                <td>{label(SEMANTIC_LABEL, tag.semantic)}</td>
                <td className="mono sub">{range(tag.min, tag.max, tag.unit)}</td>
              </tr>)}
            </tbody>
          </table>
        </div>}
      </div>
    </section>

    <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">类型参数</h3>
        <span className="sub">{type.parameters.length} 项</span>
      </div>
      <div className="panel-body flush">
        {type.parameters.length === 0 ? <div className="hint" style={{ padding: 16 }}>
          该类型没有可调参数。
        </div> : <div className="table-wrap">
          <table className="data">
            <thead><tr><th>参数</th><th>默认值</th><th>范围 / 选项</th><th>说明</th></tr></thead>
            <tbody>
              {type.parameters.map(parameter => <tr key={parameter.name}>
                <td><b>{parameter.displayName}</b><div className="sub mono">{parameter.name}</div></td>
                <td className="mono">{defaultText(parameter)}</td>
                <td className="mono">
                  {parameter.kind === 'enum'
                    ? parameter.options.join(' / ')
                    : range(parameter.min, parameter.max, parameter.unit)}
                </td>
                <td className="sub">{parameter.description || '—'}</td>
              </tr>)}
            </tbody>
          </table>
        </div>}
      </div>
    </section>

    <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">物理端口</h3>
        <span className="sub">过程耦合</span>
      </div>
      <div className="panel-body">
        {type.ports.length === 0 ? <p className="sub">没有声明物理端口。</p> : <div className="chips">
          {type.ports.map(port => <span className="chip" key={port.name}>
            {port.name} <b className="mono">{label(DIRECTION_LABEL, port.direction)}</b>
            <em>{port.kind}</em>
          </span>)}
        </div>}
        {type.wires.length > 0 && <div className="chips" style={{ marginTop: 8 }}>
          {type.wires.map(wire => <span className="chip" key={wire.devicePort + wire.peerType}>
            {wire.devicePort} → {wire.peerType}.{wire.peerPort}
          </span>)}
        </div>}
      </div>
    </section>
  </div>;
}

/**
 * 设备目录：平台目前支持哪些设备、每类设备有哪些端口、点位与参数。
 * 清单来自后端元数据接口，新增设备类型不用改前端。
 */
export function DevicesPage() {
  const { api, user } = useAuth();
  const types = useLoad(api.deviceTypes);
  const [category, setCategory] = useState('全部');
  const [query, setQuery] = useState('');
  const [selected, setSelected] = useState<string>();

  const ordered = useMemo(() => {
    const list = [...(types.data ?? [])];
    return list.sort((left, right) => {
      const a = CATEGORY_ORDER.indexOf(left.category);
      const b = CATEGORY_ORDER.indexOf(right.category);
      return (a < 0 ? 99 : a) - (b < 0 ? 99 : b) || left.displayName.localeCompare(right.displayName, 'zh-CN');
    });
  }, [types.data]);

  const filtered = useMemo(() => {
    const q = query.trim().toLowerCase();
    return ordered.filter(type => {
      if (category !== '全部' && type.category !== category) return false;
      if (!q) return true;
      return [type.displayName, type.type, type.model, type.manufacturer, type.category]
        .join(' ').toLowerCase().includes(q);
    });
  }, [ordered, category, query]);

  const current = filtered.find(type => type.type === selected) ?? filtered[0];

  if (!user) return null;

  return <section className="page">
    <div className="page-head">
      <div>
        <h2 className="page-title">设备目录</h2>
        <p className="page-sub">
          平台内置的全部设备类型：过程底座、传感器与执行器。点表、数据类型、倍率与
          可调参数都在这里，供写采集程序与核对点位时查阅。清单来自后端元数据接口，
          新增一种设备，这里会自动多出一项。
        </p>
      </div>
      <div className="page-actions">
        <Link className="btn ghost" to="/scenes/new"><Icon name="plus" /><span>用这些设备新建场景</span></Link>
      </div>
    </div>

    <div className="callout info">
      <b>读表提示：</b>一个实例只有一个站号（站号 1），地址从 40001 起连续排布，
      不按站号偏移。UInt32 占两个寄存器，字序固定 ABCD（高字在前）。
      布尔点位进线圈区（00001 起），其余进保持寄存器区。
    </div>

    <div className="catalog-layout">
      <section className="panel catalog-side">
        <div className="panel-head">
          <h3 className="panel-title">设备类型</h3>
          <span className="sub">{filtered.length} / {ordered.length} 个类型</span>
        </div>
        <div className="panel-body">
          <div className="chips">
            {CATEGORIES.map(item => {
              const count = item === '全部'
                ? ordered.length
                : ordered.filter(type => type.category === item).length;
              return <button key={item} type="button"
                className={'chip-btn' + (category === item ? ' active' : '')}
                onClick={() => setCategory(item)}>
                {item} <b className="mono">{count}</b>
              </button>;
            })}
          </div>
          <div className="search-box">
            <input className="input" type="search" placeholder="搜索名称、型号或用途"
              value={query} onChange={event => setQuery(event.target.value)}
              aria-label="搜索设备类型" />
          </div>
        </div>
        <div className="cat-list">
          {filtered.length === 0 ? <div className="empty sm">
            <div className="empty-title">没有匹配的设备类型</div>
            <div className="empty-sub">换一个分类或关键词。</div>
          </div> : filtered.map(type => <button key={type.type} type="button"
            className={'cat-item' + (current?.type === type.type ? ' active' : '')}
            onClick={() => setSelected(type.type)}>
            <span className="comp-ico"><Icon name="chip" /></span>
            <span className="cat-item-main">
              <b>{type.displayName}</b>
              <span className="sub mono">{type.model || '—'} · {type.type}</span>
            </span>
            <span className="cat-item-meta">
              <span className={'badge ' + categoryTone(type.category)}>{type.category}</span>
              <span className="sub">{type.category === '过程' ? '被控对象' : `${type.tags.length} 点位`}</span>
            </span>
          </button>)}
        </div>
      </section>

      <section className="panel catalog-main">
        <div className="panel-body">
          {current
            ? <TypeDetail type={current} />
            : <div className="empty">
              <div className="empty-title">没有可显示的设备类型</div>
              <div className="empty-sub">换一个分类或关键词。</div>
            </div>}
        </div>
      </section>
    </div>
  </section>;
}
