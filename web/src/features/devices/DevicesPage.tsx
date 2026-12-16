import { useAuth } from '../../app/auth';
import { Loading, useLoad } from '../../components/common/feedback';
import type { DeviceParameter, DeviceType } from '../../lib/api';
import { ACCESS_LABEL, DIRECTION_LABEL, PARAMETER_KIND_LABEL, SEMANTIC_LABEL, label } from '../../lib/labels';

// 分类顺序：教学里先讲传感器，再讲执行器，最后是被控的过程。
const CATEGORY_ORDER = ['传感器', '执行器', '过程'];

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

/** 一类设备的端口、点位与参数。 */
function DeviceTypeCard({ type }: { type: DeviceType }) {
  return <div className="panel deviceType">
    <div className="sectionTitle">
      <h2>{type.displayName}</h2>
      <code>{type.type}</code>
    </div>
    {type.isLegacy && <p className="muted">
      旧类型名：设备改名后为兼容已保存的模板保留，新模板请用当前类型名。
    </p>}

    <h3>端口</h3>
    {type.ports.length === 0
      ? <p className="muted">这类设备没有对外端口。</p>
      : <table className="tags">
        <thead><tr><th>端口</th><th>方向</th><th>类别</th></tr></thead>
        <tbody>
          {type.ports.map(port => <tr key={port.name}>
            <td><code>{port.name}</code></td>
            <td>{label(DIRECTION_LABEL, port.direction)}</td>
            <td>{port.kind}</td>
          </tr>)}
        </tbody>
      </table>}

    <h3>点位</h3>
    {type.tags.length === 0
      ? <p className="muted">这类设备没有点位。</p>
      : <table className="tags">
        <thead><tr><th>点位</th><th>语义</th><th>读写</th><th>量程</th></tr></thead>
        <tbody>
          {type.tags.map(tag => <tr key={tag.name}>
            <td>{tag.displayName}<small className="muted"> {tag.name}</small></td>
            <td>{label(SEMANTIC_LABEL, tag.semantic)}</td>
            <td>{label(ACCESS_LABEL, tag.access)}</td>
            <td className="mono">{range(tag.min, tag.max, tag.unit)}</td>
          </tr>)}
        </tbody>
      </table>}

    <h3>参数</h3>
    {type.parameters.length === 0
      ? <p className="muted">这类设备没有可调参数。</p>
      : <table className="tags">
        <thead><tr><th>参数</th><th>类型</th><th>默认值</th><th>取值范围</th></tr></thead>
        <tbody>
          {type.parameters.map(parameter => <tr key={parameter.name}>
            <td>{parameter.displayName}<small className="muted"> {parameter.name}</small>
              {parameter.description && <small className="muted"> {parameter.description}</small>}</td>
            <td>{label(PARAMETER_KIND_LABEL, parameter.kind)}</td>
            <td className="mono">{defaultText(parameter)}</td>
            <td className="mono">
              {parameter.kind === 'enum'
                ? parameter.options.join(' / ')
                : range(parameter.min, parameter.max, parameter.unit)}
            </td>
          </tr>)}
        </tbody>
      </table>}
  </div>;
}

/**
 * 设备目录：平台目前支持哪些设备、每类设备有哪些端口、点位与参数。
 * 清单来自后端元数据接口，新增设备类型不用改前端。
 */
export function DevicesPage() {
  const { api, user } = useAuth();
  const types = useLoad(api.deviceTypes);

  if (!user) return null;

  const groups = new Map<string, DeviceType[]>();
  for (const type of types.data ?? []) {
    const list = groups.get(type.category) ?? [];
    list.push(type);
    groups.set(type.category, list);
  }
  const ordered = [...groups.entries()].sort(([left], [right]) => {
    const a = CATEGORY_ORDER.indexOf(left);
    const b = CATEGORY_ORDER.indexOf(right);
    return (a < 0 ? 99 : a) - (b < 0 ? 99 : b) || left.localeCompare(right, 'zh-CN');
  });

  return <section>
    <div className="sectionTitle">
      <h1>设备目录</h1>
      <button className="plain" onClick={types.reload}>刷新</button>
    </div>
    <p className="muted">
      这份清单来自后端：端口与点位按实际构建的设备推导，参数是设备作者登记的。
      新增一种设备，这里会自动多出一项，前端不用跟着改。
    </p>

    {!types.data ? <Loading {...types} /> : types.data.length === 0
      ? <p className="empty">还没有注册任何设备类型。</p>
      : <div className="stack">
        {ordered.map(([category, list]) => <div key={category}>
          <h2 className="groupTitle">{category}</h2>
          {list.map(type => <DeviceTypeCard key={type.type} type={type} />)}
        </div>)}
      </div>}
  </section>;
}
