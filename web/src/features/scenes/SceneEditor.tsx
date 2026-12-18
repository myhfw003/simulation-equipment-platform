import { useState, type ReactNode } from 'react';
import { useNavigate, useParams } from 'react-router';
import { useAuth } from '../../app/auth';
import { Loading, useAction, useLoad } from '../../components/common/feedback';
import { Badge, Panel } from '../../components/common/ui';
import type {
  Api, DeviceParameter, DeviceType, ProcessParameter, Scene, SceneOutdoor,
} from '../../lib/api';

/**
 * 场景编辑器。
 *
 * 场景 = 过程底座 + 室外条件 + 设备清单 + 剧本故障。清单里的一切引用都用
 * 「第几组第几台」，与设备名解耦：设备名是展开时才生成的，场景定义里不该出现它。
 *
 * 参数表单全部由后端元数据生成：过程底座的参数照 `process-types` 给的清单，
 * 设备参数照 `devices/types` 给的清单，前端不硬编码任何一张参数表。
 */

/** 编辑中的设备组。 */
interface DraftGroup {
  type: string;
  count: number;
  source: string;
  /** 整组参数覆盖。值用字符串存：空串表示「不覆盖，用默认值」。 */
  parameters: Record<string, string>;
  /** 逐台参数覆盖。下标对应组内第几台。 */
  perDevice: (Record<string, string> | null)[];
  /** 逐台显示名。下标对应组内第几台。 */
  displayNames: (string | null)[];
}

/** 编辑中的剧本故障。 */
interface DraftFault {
  groupIndex: number;
  deviceIndex: number;
  tagName: string;
  kind: string;
  startSeconds: number;
  /** null 表示不恢复。 */
  endSeconds: number | null;
  magnitude: number;
  note: string;
}

interface Draft {
  name: string;
  description: string;
  isPublic: boolean;
  processType: string;
  processParameters: Record<string, string>;
  startTime: string;
  stepSeconds: number;
  outdoor: SceneOutdoor;
  devices: DraftGroup[];
  faults: DraftFault[];
}

const SOURCE_OPTIONS = [
  { value: 'Generated', label: '现场生成' },
  { value: 'Stock', label: '取自库存' },
];

const FAULT_KINDS = [
  { value: 'offline', label: '断线', magnitude: '' },
  { value: 'stuck', label: '卡滞', magnitude: '' },
  { value: 'drift', label: '漂移', magnitude: '每秒偏差' },
  { value: 'noise', label: '噪声', magnitude: '标准差' },
];

const OUTDOOR_MODES = [
  { value: 'constant', label: '恒定' },
  { value: 'diurnal', label: '日变化' },
];

function emptyGroup(type = ''): DraftGroup {
  return { type, count: 1, source: 'Generated', parameters: {}, perDevice: [null], displayNames: [null] };
}

function emptyDraft(): Draft {
  return {
    name: '',
    description: '',
    isPublic: false,
    processType: 'GreenhouseProcess',
    processParameters: {},
    startTime: '08:00:00',
    stepSeconds: 0.1,
    outdoor: { mode: 'constant', temperature: 20, light: 60000, humidity: 60, co2: 420 },
    devices: [emptyGroup()],
    faults: [],
  };
}

/** 场景 → 编辑草稿。 */
function toDraft(scene: Scene): Draft {
  const strings = (source: Record<string, number> | undefined) =>
    Object.fromEntries(Object.entries(source ?? {}).map(([key, value]) => [key, String(value)]));

  return {
    name: scene.name,
    description: scene.description,
    isPublic: scene.isPublic,
    processType: scene.processType,
    processParameters: strings(scene.processParameters),
    startTime: scene.startTime,
    stepSeconds: scene.stepSeconds,
    outdoor: { ...scene.outdoor },
    devices: scene.devices.map(item => ({
      type: item.type,
      count: item.count,
      source: item.source ?? 'Generated',
      parameters: strings(item.parameters),
      // 逐台的两张表按下标对应组内第几台，长度对齐到台数：
      // 下标乱了，「第 2 台」就会写到别的设备上。
      perDevice: Array.from({ length: item.count }, (_, index) => {
        const overrides = item.perDevice?.[index];
        return overrides ? strings(overrides) : null;
      }),
      displayNames: Array.from({ length: item.count }, (_, index) => item.displayNames?.[index] ?? null),
    })),
    faults: scene.faults.map(fault => ({ ...fault, note: fault.note ?? '' })),
  };
}

/**
 * 草稿 → 场景。
 *
 * 空串与 null 都不提交：后端会把「没填」与「填了零」当回事。
 * 没选类型的设备组整组丢掉，剧本故障里的组号跟着重排——
 * 后端校验故障引用的组号是「存进去的清单」里的序号。
 */
function toScene(draft: Draft): Partial<Scene> {
  const numbers = (source: Record<string, string>): Record<string, number> | undefined => {
    const result: Record<string, number> = {};
    let any = false;
    for (const [key, raw] of Object.entries(source)) {
      if (raw.trim() === '') continue;
      const value = Number(raw);
      if (!Number.isFinite(value)) continue;
      result[key] = value;
      any = true;
    }
    return any ? result : undefined;
  };

  // 只留选了类型的组，并记住原下标 → 新下标。
  const groups = draft.devices.filter(group => group.type);
  const remap = new Map<number, number>();
  groups.forEach((group, index) => remap.set(draft.devices.indexOf(group), index));

  return {
    name: draft.name,
    description: draft.description,
    isPublic: draft.isPublic,
    processType: draft.processType,
    processParameters: numbers(draft.processParameters),
    startTime: draft.startTime,
    stepSeconds: draft.stepSeconds,
    outdoor: draft.outdoor,
    devices: groups.map(group => ({
      type: group.type,
      count: group.count,
      source: group.source,
      parameters: numbers(group.parameters),
      perDevice: group.perDevice.map(overrides => (overrides ? numbers(overrides) ?? null : null)),
      displayNames: group.displayNames.map(name => (name && name.trim() ? name.trim() : null)),
    })),
    faults: draft.faults
      .filter(fault => remap.has(fault.groupIndex))
      .map(fault => ({
        groupIndex: remap.get(fault.groupIndex)!,
        deviceIndex: fault.deviceIndex,
        tagName: fault.tagName,
        kind: fault.kind,
        startSeconds: fault.startSeconds,
        endSeconds: fault.endSeconds,
        magnitude: fault.magnitude,
        note: fault.note.trim() || null,
      })),
  };
}

/** 参数输入框的元数据：数值或枚举。 */
function paramLabel(parameter: DeviceParameter | ProcessParameter) {
  return parameter.displayName + (parameter.unit ? `（${parameter.unit}）` : '');
}

/** 数值输入。空串代表不覆盖。 */
function NumberField({ label, value, onChange, placeholder, min, max, step, title }: {
  label?: string;
  value: string;
  onChange: (value: string) => void;
  placeholder?: string;
  min?: number | null;
  max?: number | null;
  step?: number;
  title?: string;
}) {
  const input = <input className="input" type="number" value={value} step={step ?? 'any'}
    min={min ?? undefined} max={max ?? undefined} placeholder={placeholder} title={title}
    onChange={event => onChange(event.target.value)} />;
  if (!label) return input;
  return <label className="field">
    <span className="label">{label}</span>
    {input}
  </label>;
}

/** 枚举输入。选项本身就是值，不另编一套下标。 */
function EnumField({ label, value, options, onChange }: {
  label: string;
  value: string;
  options: string[];
  onChange: (value: string) => void;
}) {
  return <label className="field">
    <span className="label">{label}</span>
    <select className="select" value={value} onChange={event => onChange(event.target.value)}>
      <option value="">默认</option>
      {options.map(option =>
        <option key={option} value={option}>
          {option === '0' ? '0（否）' : option === '1' ? '1（是）' : option}
        </option>)}
    </select>
  </label>;
}

/** 一组参数输入。空值表示不覆盖。 */
function ParameterFields({ parameters, values, onChange }: {
  parameters: (DeviceParameter | ProcessParameter)[];
  values: Record<string, string>;
  onChange: (next: Record<string, string>) => void;
}) {
  if (!parameters.length) return <p className="hint">这个类型没有可调参数。</p>;
  return <div className="form-grid cols-4">
    {parameters.map(parameter => {
      const value = values[parameter.name] ?? '';
      const set = (next: string) => {
        const copy = { ...values };
        if (next === '') delete copy[parameter.name];
        else copy[parameter.name] = next;
        onChange(copy);
      };
      if (parameter.kind === 'enum') {
        return <EnumField key={parameter.name} label={paramLabel(parameter)}
          value={value} options={parameter.options} onChange={set} />;
      }
      return <NumberField key={parameter.name} label={paramLabel(parameter)}
        value={value} min={parameter.min} max={parameter.max}
        placeholder={parameter.defaultNumber === null ? '默认' : `默认 ${parameter.defaultNumber}`}
        onChange={set} />;
    })}
  </div>;
}

/**
 * 逐台可覆盖的参数：校准入口那几个。
 *
 * 同型号设备的读数不一样，靠的就是校准偏差：设备库按类型派生随机偏差，
 * 教师在场景里填了具体值就用它。别的参数（采样周期、噪声标准差）整组设一次就够，
 * 逐台再填一遍只是噪音。
 */
function calibrationParams(meta: DeviceType): DeviceParameter[] {
  const names = new Set(meta.calibrations.map(entry => entry.parameterName));
  return meta.parameters.filter(parameter => names.has(parameter.name));
}

/**
 * 组件 Id 预览。
 *
 * 与后端 `DeviceGroupService.ToItemsByShortName` 同一套规则：短名加序号，
 * 同类型跨组连续编号。预览出来的 Id 要与展开后真正拿到的 Id 一致，
 * 否则剧本故障引用的「第几组第几台」会指错设备。
 */
function previewComponentIds(groups: DraftGroup[], types: DeviceType[]): string[][] {
  const counters = new Map<string, number>();
  return groups.map(group => {
    const meta = types.find(item => item.type === group.type);
    const shortName = meta?.shortName || group.type || 'dev';
    const result: string[] = [];
    for (let index = 0; index < group.count; index++) {
      const next = (counters.get(shortName) ?? 0) + 1;
      counters.set(shortName, next);
      result.push(next === 1 ? shortName : `${shortName}${next}`);
    }
    return result;
  });
}

/** 过程底座的参数表单。底座换了就重挂，免得表单停在旧清单上。 */
function ProcessParameters({ api, type, values, onChange }: {
  api: Api;
  type: string;
  values: Record<string, string>;
  onChange: (next: Record<string, string>) => void;
}) {
  const meta = useLoad(() => api.processType(type));
  return <>
    <p className="hint">
      过程底座：<code>{type}</code>。参数清单由后端给出，改动只影响这一份场景。
    </p>
    {meta.data
      ? <ParameterFields parameters={meta.data.parameters} values={values} onChange={onChange} />
      : <p className="sub">{meta.error ?? '正在加载参数清单…'}</p>}
  </>;
}

/**
 * 场景表单。
 *
 * 用 key 挂载：场景换了就整个重建，草稿从新场景灌进来，
 * 不用在渲染里改状态。
 */
function SceneForm({ api, scene, types, processTypes }: {
  api: Api;
  scene: Scene | null;
  types: DeviceType[];
  processTypes: string[];
}) {
  const navigate = useNavigate();
  const action = useAction();
  const [draft, setDraft] = useState<Draft>(() => (scene ? toDraft(scene) : emptyDraft()));

  const componentIds = previewComponentIds(draft.devices, types);
  const deviceTotal = draft.devices.reduce((sum, group) => sum + group.count, 0);
  const processType = processTypes.includes(draft.processType)
    ? draft.processType
    : (processTypes[0] ?? 'GreenhouseProcess');

  function patch(next: Partial<Draft>) {
    setDraft(current => ({ ...current, ...next }));
  }

  function patchGroup(index: number, next: Partial<DraftGroup>) {
    setDraft(current => ({
      ...current,
      devices: current.devices.map((group, position) =>
        position === index ? { ...group, ...next } : group),
    }));
  }

  function patchFault(index: number, next: Partial<DraftFault>) {
    setDraft(current => ({
      ...current,
      faults: current.faults.map((fault, position) =>
        position === index ? { ...fault, ...next } : fault),
    }));
  }

  function setCount(index: number, count: number) {
    const group = draft.devices[index];
    const size = Math.max(1, Math.min(200, Math.floor(count) || 1));
    patchGroup(index, {
      count: size,
      perDevice: Array.from({ length: size }, (_, position) => group.perDevice[position] ?? null),
      displayNames: Array.from({ length: size }, (_, position) => group.displayNames[position] ?? null),
    });
  }

  async function save() {
    if (!draft.name.trim()) throw new Error('场景要有名字。');
    const groups = draft.devices.filter(group => group.type);
    if (!groups.length) throw new Error('场景里至少要有一种设备。');
    const payload = toScene(draft);
    // 故障引用的是「第几组第几台」：组号要落在留下来的组里，台号要落在这一组的台数内。
    payload.faults?.forEach(fault => {
      const group = payload.devices?.[fault.groupIndex];
      if (!group) throw new Error('有剧本故障指向了不存在的设备组。');
      if (fault.deviceIndex >= group.count) throw new Error('有剧本故障指向了不存在的设备。');
    });
    await api.saveScene(payload, scene?.id);
    navigate('/scenes');
  }

  return <>
    <div className="page-head">
      <div>
        <div className="crumb"><button className="link sub" onClick={() => navigate('/scenes')}>← 场景库</button></div>
        <h2 className="page-title">{scene ? '修改场景' : '新建场景'}</h2>
        <p className="page-sub">
          场景是清单，不是实物：开实例时按清单生成设备，每台有自己的序列号与校准偏差，
          接线与寄存器地址自动排好。清单里的一切引用都用「第几组第几台」。
        </p>
      </div>
      <div className="page-actions">
        <button className="btn ghost" onClick={() => navigate('/scenes')}>取消</button>
        <button className="btn primary" disabled={action.pending}
          onClick={() => void action.run(save)}>
          {action.pending ? '保存中…' : scene ? '保存修改' : '创建场景'}
        </button>
      </div>
    </div>
    {action.error && <div className="callout bad" role="alert">{action.error}</div>}

    <div className="editor-grid">
      <div className="od-stack" style={{ '--od-gap': '16px' } as React.CSSProperties}>
        <Panel title="基本信息">
          <div className="od-stack" style={{ '--od-gap': '12px' } as React.CSSProperties}>
            <div className="form-grid cols-2">
              <label className="field">
                <span className="label">场景名称</span>
                <input className="input" value={draft.name} maxLength={40}
                  placeholder="例如 温室教学箱"
                  onChange={event => patch({ name: event.target.value })} />
              </label>
              <label className="field">
                <span className="label">可见性</span>
                <label className="check">
                  <input type="checkbox" checked={draft.isPublic}
                    onChange={event => patch({ isPublic: event.target.checked })} />
                  <span>公开到场景库（所有登录用户可开实例，只有作者能改）</span>
                </label>
              </label>
            </div>
            <label className="field">
              <span className="label">用途说明</span>
              <textarea className="textarea" value={draft.description} maxLength={300} rows={2}
                placeholder="这个场景用来做什么、点表里有哪些要点"
                onChange={event => patch({ description: event.target.value })} />
            </label>
            <div className="form-grid cols-2">
              <label className="field">
                <span className="label">仿真起始时刻</span>
                <input className="input" value={draft.startTime}
                  onChange={event => patch({ startTime: event.target.value })} />
              </label>
              <NumberField label="仿真步长（秒）" value={String(draft.stepSeconds)}
                step={0.1} min={0.01}
                onChange={value => patch({ stepSeconds: Number(value) || 0.1 })} />
            </div>
          </div>
        </Panel>

        <Panel title="室外条件">
          <div className="od-stack" style={{ '--od-gap': '12px' } as React.CSSProperties}>
            <label className="field" style={{ maxWidth: '320px' }}>
              <span className="label">模式</span>
              <select className="select" value={draft.outdoor.mode}
                onChange={event => patch({
                  outdoor: { ...draft.outdoor, mode: event.target.value },
                })}>
                {OUTDOOR_MODES.map(mode =>
                  <option key={mode.value} value={mode.value}>{mode.label}</option>)}
              </select>
            </label>
            <div className="form-grid cols-4">
              <NumberField label="室外气温（℃）" value={String(draft.outdoor.temperature)}
                step={0.1}
                onChange={value => patch({ outdoor: { ...draft.outdoor, temperature: Number(value) } })} />
              <NumberField label="室外光照（lux）" value={String(draft.outdoor.light)}
                step={1000}
                onChange={value => patch({ outdoor: { ...draft.outdoor, light: Number(value) } })} />
              <NumberField label="室外湿度（%RH）" value={String(draft.outdoor.humidity)}
                step={1} min={0} max={100}
                onChange={value => patch({ outdoor: { ...draft.outdoor, humidity: Number(value) } })} />
              <NumberField label="室外 CO₂（ppm）" value={String(draft.outdoor.co2)}
                step={1} min={0}
                onChange={value => patch({ outdoor: { ...draft.outdoor, co2: Number(value) } })} />
            </div>
            <p className="hint">
              {draft.outdoor.mode === 'diurnal'
                ? '日变化：室外气温与光照按平台默认曲线走（均温 18℃、幅值 8℃、峰值光照 80000 lux），上面的气温与光照两栏不生效；湿度与 CO₂ 仍是定值。'
                : '恒定：整个仿真过程中室外条件不变。'}
            </p>
          </div>
        </Panel>

        <Panel title="过程底座">
          <div className="od-stack" style={{ '--od-gap': '12px' } as React.CSSProperties}>
            {processTypes.length > 1 && <label className="field" style={{ maxWidth: '320px' }}>
              <span className="label">底座类型</span>
              <select className="select" value={processType}
                onChange={event => patch({ processType: event.target.value })}>
                {processTypes.map(item => <option key={item} value={item}>{item}</option>)}
              </select>
            </label>}
            <ProcessParameters key={processType} api={api} type={processType}
              values={draft.processParameters}
              onChange={values => patch({ processParameters: values })} />
          </div>
        </Panel>

        <Panel title="设备清单" tools={<Badge tone="muted">
          {draft.devices.filter(group => group.type).length} 组 · {deviceTotal} 台
        </Badge>}>
          <div className="od-stack" style={{ '--od-gap': '12px' } as React.CSSProperties}>
            {draft.devices.map((group, groupIndex) => {
              const meta = types.find(item => item.type === group.type);
              const ids = componentIds[groupIndex] ?? [];
              return <section className="group-card" key={groupIndex}>
                <div className="group-head">
                  <span className="g-no mono">{String(groupIndex + 1).padStart(2, '0')}</span>
                  <select className="select" aria-label="设备类型" value={group.type}
                    onChange={event => patchGroup(groupIndex, {
                      type: event.target.value,
                      parameters: {},
                      perDevice: [null],
                      displayNames: [null],
                    })}>
                    <option value="">选择设备类型…</option>
                    {types.map(item =>
                      <option key={item.type} value={item.type}>
                        {item.displayName}{item.model ? `（${item.model}）` : ''}
                      </option>)}
                  </select>
                  <label className="inline-field">
                    <span>数量</span>
                    <input className="input sm-input" type="number" min={1} max={200}
                      value={group.count}
                      onChange={event => setCount(groupIndex, Number(event.target.value))} />
                  </label>
                  <select className="select" aria-label="设备来源" value={group.source}
                    onChange={event => patchGroup(groupIndex, { source: event.target.value })}>
                    {SOURCE_OPTIONS.map(option =>
                      <option key={option.value} value={option.value}>{option.label}</option>)}
                  </select>
                  <button className="btn ghost sm danger-text" type="button"
                    onClick={() => patch({
                      devices: draft.devices.filter((_, position) => position !== groupIndex),
                    })}>移除</button>
                </div>
                <div className="group-body">
                  {meta && <p className="hint">
                    {meta.manufacturer || '通用型'}{meta.model ? ` · ${meta.model}` : ''}。
                    同一组多台按短名连续编号：{ids.map(id =>
                      <code key={id} className="mono">{id}</code>)}
                  </p>}
                  {meta && <div className="dev-lines">
                    {ids.map((id, index) => <div className="dev-line" key={id}>
                      <span className="mono g-idx">{id}</span>
                      <input className="input" maxLength={12} placeholder="位置标签（如 中央、近风口）"
                        value={group.displayNames[index] ?? ''}
                        onChange={event => {
                          const names = group.displayNames.slice();
                          names[index] = event.target.value;
                          patchGroup(groupIndex, { displayNames: names });
                        }} />
                      {calibrationParams(meta).map(parameter =>
                        <input key={parameter.name} className="input sm-input" type="number" step="any"
                          title={`${paramLabel(parameter)}：逐台覆盖，留空用随机偏差`}
                          placeholder={parameter.displayName}
                          value={group.perDevice[index]?.[parameter.name] ?? ''}
                          onChange={event => {
                            const perDevice = group.perDevice.slice();
                            const current = { ...(perDevice[index] ?? {}) };
                            if (event.target.value === '') delete current[parameter.name];
                            else current[parameter.name] = event.target.value;
                            perDevice[index] = current;
                            patchGroup(groupIndex, { perDevice });
                          }} />)}
                    </div>)}
                  </div>}
                  {meta && <details className="details">
                    <summary>本组统一参数覆盖（留空使用默认值）</summary>
                    <ParameterFields parameters={meta.parameters}
                      values={group.parameters}
                      onChange={values => patchGroup(groupIndex, { parameters: values })} />
                  </details>}
                </div>
              </section>;
            })}
            <div>
              <button className="btn ghost" type="button"
                onClick={() => patch({ devices: [...draft.devices, emptyGroup()] })}>
                添加设备组
              </button>
            </div>
            <p className="hint">
              每台一行：左边是位置标签（会显示在设备名上），右边是逐台参数覆盖。
              同型号的设备可以有各自的校准偏差——三支探头辨识一类课就靠这个。
              取自库存的设备照抄母本的特征，逐台覆盖对它不生效。
            </p>
          </div>
        </Panel>

        <Panel title="剧本故障" tools={<Badge tone="muted">{draft.faults.length} 条</Badge>}>
          <div className="od-stack" style={{ '--od-gap': '8px' } as React.CSSProperties}>
            {draft.faults.map((fault, faultIndex) => {
              const group = draft.devices[fault.groupIndex];
              const meta = types.find(item => item.type === group?.type);
              const tags = (meta?.tags ?? []).filter(tag => tag.semantic === 'Measurement');
              const kind = FAULT_KINDS.find(item => item.value === fault.kind);
              return <div className="sf-row" key={faultIndex}>
                <select className="select" aria-label="设备组" value={String(fault.groupIndex)}
                  onChange={event => {
                    const groupIndex = Number(event.target.value);
                    const nextMeta = types.find(item => item.type === draft.devices[groupIndex]?.type);
                    const first = nextMeta?.tags.find(tag => tag.semantic === 'Measurement');
                    patchFault(faultIndex, {
                      groupIndex,
                      deviceIndex: 0,
                      tagName: first?.name ?? '',
                    });
                  }}>
                  {draft.devices.map((item, index) =>
                    <option key={index} value={String(index)} disabled={!item.type}>
                      第 {index + 1} 组 · {types.find(type => type.type === item.type)?.displayName ?? '未选类型'}
                    </option>)}
                </select>
                <select className="select" aria-label="第几台" value={String(fault.deviceIndex)}
                  onChange={event => patchFault(faultIndex, { deviceIndex: Number(event.target.value) })}>
                  {Array.from({ length: Math.max(1, group?.count ?? 1) }, (_, index) =>
                    <option key={index} value={String(index)}>第 {index + 1} 台</option>)}
                </select>
                <select className="select" aria-label="点位" value={fault.tagName}
                  onChange={event => patchFault(faultIndex, { tagName: event.target.value })}>
                  {tags.length === 0 && <option value="">该类型没有测量点位</option>}
                  {tags.map(tag =>
                    <option key={tag.name} value={tag.name}>{tag.displayName}（{tag.name}）</option>)}
                </select>
                <select className="select" aria-label="故障种类" value={fault.kind}
                  onChange={event => patchFault(faultIndex, { kind: event.target.value })}>
                  {FAULT_KINDS.map(item =>
                    <option key={item.value} value={item.value}>{item.label} · {item.value}</option>)}
                </select>
                <label className="inline-field">
                  <span>开始（仿真秒）</span>
                  <input className="input sm-input" type="number" min={0} step={1}
                    value={fault.startSeconds}
                    onChange={event => patchFault(faultIndex, {
                      startSeconds: Number(event.target.value) || 0,
                    })} />
                </label>
                <label className="inline-field">
                  <span>结束（空＝不恢复）</span>
                  <input className="input sm-input" type="number" min={0} step={1}
                    value={fault.endSeconds ?? ''}
                    onChange={event => patchFault(faultIndex, {
                      endSeconds: event.target.value === '' ? null : Number(event.target.value),
                    })} />
                </label>
                {kind && kind.magnitude && <label className="inline-field">
                  <span>{kind.magnitude}</span>
                  <input className="input sm-input" type="number" step="any" value={fault.magnitude}
                    onChange={event => patchFault(faultIndex, {
                      magnitude: Number(event.target.value) || 0,
                    })} />
                </label>}
                <input className="input" maxLength={40} placeholder="备注（如 近风口停测）"
                  value={fault.note ?? ''}
                  onChange={event => patchFault(faultIndex, { note: event.target.value })} />
                <button className="btn ghost sm danger-text" type="button"
                  onClick={() => patch({
                    faults: draft.faults.filter((_, position) => position !== faultIndex),
                  })}>移除</button>
              </div>;
            })}
            <div>
              <button className="btn ghost" type="button"
                onClick={() => {
                  const firstGroup = draft.devices.findIndex(group => group.type);
                  if (firstGroup < 0) return;
                  const meta = types.find(item => item.type === draft.devices[firstGroup].type);
                  const tag = meta?.tags.find(item => item.semantic === 'Measurement');
                  patch({
                    faults: [...draft.faults, {
                      groupIndex: firstGroup,
                      deviceIndex: 0,
                      tagName: tag?.name ?? '',
                      kind: 'offline',
                      startSeconds: 30,
                      endSeconds: 60,
                      magnitude: 0,
                      note: '',
                    }],
                  });
                }}>添加剧本故障</button>
            </div>
            <p className="hint">
              剧本故障随场景保存，实例从仿真 0 秒起按时间窗自动触发。
              故障真值只对教师与管理员可见，学生看到的是现象：质量戳变了、读数不更新了。
            </p>
          </div>
        </Panel>
      </div>

      <div className="editor-side">
        <Panel title="清单摘要">
          <div className="check-stats">
            <div><b className="mono">{draft.devices.filter(group => group.type).length}</b><span>个设备组</span></div>
            <div><b className="mono">{deviceTotal}</b><span>台设备</span></div>
            <div><b className="mono">{draft.faults.length}</b><span>条剧本故障</span></div>
          </div>
          <div className="check-list">
            {draft.devices.map((group, index) => {
              const meta = types.find(item => item.type === group.type);
              return <div className="check-group" key={index}>
                <div className="check-group-head">
                  <span className="mono">第 {index + 1} 组</span>
                  <b>{meta?.displayName ?? '未选类型'}</b>
                  <span className="sub">×{group.count} · {group.source === 'Stock' ? '库存' : '生成'}</span>
                </div>
                <div className="sub mono">
                  {(componentIds[index] ?? []).join('、') || '—'}
                </div>
              </div>;
            })}
          </div>
          <p className="hint">
            地址与站号在展开时自动排：按清单顺序从 40001 起连续分配，一个实例一个站号。
            组件 Id 就是上面这些短名——剧本故障按「第几组第几台」引用，展开时换成对应组件。
          </p>
        </Panel>
      </div>
    </div>
  </>;
}

/** 路由：/scenes/new 与 /scenes/:id/edit。 */
export function SceneEditorRoute() {
  const { api } = useAuth();
  const { id } = useParams();
  const sceneId = id ? Number(id) : undefined;
  const scene = useLoad(() => (sceneId ? api.scene(sceneId) : Promise.resolve(null)));
  const types = useLoad(api.deviceTypes);
  const processTypes = useLoad(() => api.processTypes());

  if (!scene.data && scene.loading) return <Loading {...scene} />;
  if (scene.error) return <p role="alert">{scene.error}</p>;
  if (sceneId && !scene.data) return <p role="alert">没有这个场景。</p>;

  return <SceneForm key={sceneId ?? 'new'} api={api} scene={scene.data ?? null}
    types={types.data ?? []} processTypes={processTypes.data ?? ['GreenhouseProcess']} />;
}

export type { ReactNode };
