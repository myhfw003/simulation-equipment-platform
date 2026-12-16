import { lazy, Suspense, useEffect, useMemo, useState } from 'react';
import type {
  Api, DeviceType, SceneTemplate, TemplateBinding, TemplateComponent,
  TemplateConnection, TemplateFault,
} from '../../lib/api';
import { useAction, useLoad } from '../../components/common/feedback';

// 画布连着 React Flow，包体不小；按需加载，学生打开控制台时不用下载它。
const TemplateCanvas = lazy(() => import('./TemplateCanvas')
  .then(module => ({ default: module.TemplateCanvas })));

const AREAS = [
  { value: 'holding', text: '保持寄存器 40001' },
  { value: 'input', text: '输入寄存器 30001' },
  { value: 'coil', text: '线圈 00001' },
  { value: 'discrete', text: '离散输入 10001' },
];

const BYTE_ORDERS = ['ABCD', 'BADC', 'CDAB', 'DCBA'];

const FAULT_KINDS = [
  { value: 'offline', text: '断线' },
  { value: 'stuck', text: '卡滞' },
  { value: 'drift', text: '漂移' },
  { value: 'noise', text: '噪声' },
];

function blankTemplate(): SceneTemplate {
  return {
    schemaVersion: 1,
    name: '',
    stepSeconds: 0.1,
    startTime: '08:00:00',
    outdoor: {
      mode: 'constant', temperature: 20, light: 60000, humidity: 60, co2: 420,
      meanTemperature: 18, temperatureAmplitude: 8, peakLight: 80000,
    },
    components: [], connections: [], bindings: [], faults: [],
  };
}

/**
 * 某类型组件的默认参数值。
 * 数值参数取默认值；枚举参数的取值就是选项里的数字（模板里参数按数值存）。
 */
export function defaultParameters(type: DeviceType): Record<string, number> {
  const result: Record<string, number> = {};
  for (const parameter of type.parameters) {
    if (parameter.kind === 'enum') {
      const chosen = parameter.options.find(option => option === parameter.defaultText)
        ?? parameter.options[0] ?? '0';
      result[parameter.name] = Number(chosen);
    } else {
      result[parameter.name] = parameter.defaultNumber ?? 0;
    }
  }
  return result;
}

/** 前端自检：只查能一眼看出的问题，其余交给后端校验并把它的中文提示显示出来。 */
function validate(form: SceneTemplate): string | null {
  if (!form.name.trim()) return '模板名称不能为空。';
  if (!form.components.length) return '模板至少要有一个组件。';

  const ids = new Set<string>();
  for (const component of form.components) {
    if (!component.id.trim()) return '组件 Id 不能为空。';
    if (ids.has(component.id)) return `组件 Id 重复：${component.id}。`;
    ids.add(component.id);
  }
  for (const connection of form.connections) {
    if (!connection.from || !connection.to) return '每条连线都要选两个端点。';
  }
  for (const binding of form.bindings) {
    if (!binding.component || !binding.tag) return '每条绑定都要选组件与点位。';
    if (!Number.isInteger(binding.address) || binding.address < 0) return '寄存器地址不能为负。';
  }
  for (const fault of form.faults) {
    if (!fault.component || !fault.tag) return '每条故障都要选组件与点位。';
    if (fault.startSeconds < 0) return '故障生效时刻不能为负。';
    if (fault.endSeconds !== null && fault.endSeconds < fault.startSeconds) {
      return '故障失效时刻不能早于生效时刻。';
    }
  }
  return null;
}

/** 参数输入区：按设备类型登记的参数生成表单，不在前端硬编码设备清单。 */
export function ParameterFields({ component, type, onChange }: {
  component: TemplateComponent;
  type: DeviceType | undefined;
  onChange: (name: string, value: number) => void;
}) {
  if (!type) return <span className="muted">未知类型</span>;
  if (!type.parameters.length) return <span className="muted">无可调参数</span>;

  return <div className="paramGrid">
    {type.parameters.map(parameter => {
      const value = component.parameters[parameter.name];
      const label = parameter.displayName + (parameter.unit ? `（${parameter.unit}）` : '');

      if (parameter.kind === 'enum') {
        const options = parameter.options.map(text => ({ text, value: Number(text) }));
        const known = options.some(option => option.value === value);
        return <label key={parameter.name} className="inline" title={parameter.description}>
          {label}
          <select
            value={String(value)}
            onChange={event => onChange(parameter.name, Number(event.target.value))}
            aria-label={`${component.id} ${parameter.displayName}`}>
            {!known && <option value={String(value)}>{value}</option>}
            {options.map(option => <option key={option.text} value={option.value}>{option.text}</option>)}
          </select>
        </label>;
      }

      return <label key={parameter.name} className="inline" title={parameter.description}>
        {label}
        <input
          type="number"
          value={value}
          step="any"
          min={parameter.min ?? undefined}
          max={parameter.max ?? undefined}
          onChange={event => {
            const parsed = Number(event.target.value);
            onChange(parameter.name, Number.isFinite(parsed) ? parsed : 0);
          }}
          aria-label={`${component.id} ${parameter.displayName}`} />
      </label>;
    })}
  </div>;
}

type Props = { api: Api; templateId?: number; onDone: (id: number) => void };

/**
 * 场景模板编辑器：组件与参数、连线、寄存器绑定、故障声明。
 * 参数与端口来自设备类型元数据；模板 JSON 由后端做权威校验。
 */
export function TemplateEditor({ api, templateId, onDone }: Props) {
  const action = useAction();
  const types = useLoad(api.deviceTypes);
  const [form, setForm] = useState<SceneTemplate>(blankTemplate);
  const [loaded, setLoaded] = useState(!templateId);
  // 组件与连线有两种编辑方式：画布（可视化）与表格（精确改地址类字段）。
  const [view, setView] = useState<'canvas' | 'table'>('canvas');

  const existing = useLoad(() => templateId ? api.template(templateId) : Promise.resolve(blankTemplate()));

  // 载入已有模板。useLoad 的数据在刷新时会换新对象，所以只认第一次。
  useEffect(() => {
    if (!loaded && existing.data) {
      setForm(existing.data);
      setLoaded(true);
    }
  }, [existing.data, loaded]);

  const typeOf = (type: string) => types.data?.find(item => item.type === type);

  const endpoints = useMemo(() => {
    const list: string[] = [];
    for (const component of form.components) {
      for (const port of typeOf(component.type)?.ports ?? []) {
        list.push(`${component.id}.${port.name}`);
      }
    }
    return list;
  }, [form.components, types.data]);

  const pointsOf = (componentId: string) => {
    const component = form.components.find(item => item.id === componentId);
    if (!component) return [];
    return (typeOf(component.type)?.tags ?? []).map(tag => tag.name);
  };

  function patch(next: Partial<SceneTemplate>) {
    setForm(previous => ({ ...previous, ...next }));
  }

  function setComponent(index: number, next: TemplateComponent) {
    patch({ components: form.components.map((item, i) => i === index ? next : item) });
  }

  function setConnection(index: number, next: TemplateConnection) {
    patch({ connections: form.connections.map((item, i) => i === index ? next : item) });
  }

  function setBinding(index: number, next: TemplateBinding) {
    patch({ bindings: form.bindings.map((item, i) => i === index ? next : item) });
  }

  function setFault(index: number, next: TemplateFault) {
    patch({ faults: form.faults.map((item, i) => i === index ? next : item) });
  }

  function addComponent() {
    const type = types.data?.[0];
    if (!type) return;
    const id = uniqueId(form.components, 'c');
    patch({
      components: [...form.components, { id, type: type.type, parameters: defaultParameters(type) }],
    });
  }

  function changeType(index: number, type: string) {
    const meta = typeOf(type);
    const current = form.components[index];
    // 换类型后参数也要换：旧类型的参数名对新类型多半不存在。
    setComponent(index, { ...current, type, parameters: meta ? defaultParameters(meta) : {} });
  }

  async function save() {
    const problem = validate(form);
    if (problem) throw new Error(problem);
    const saved = templateId
      ? await api.updateTemplate(templateId, form)
      : await api.createTemplate(form);
    onDone(saved.id);
  }

  return <section className="editor">
    <div className="sectionTitle">
      <h1>{templateId ? '编辑场景模板' : '新建场景模板'}</h1>
      <div className="buttons">
        <button className="primary" disabled={action.pending} onClick={() => void action.run(save)}>
          {action.pending ? '保存中…' : '保存'}
        </button>
      </div>
    </div>
    {action.error && <p role="alert">{action.error}</p>}
    {!types.data ? <p className="muted">正在读取设备类型…</p> : <>

      <div className="panel">
        <h2>基本信息</h2>
        <div className="paramGrid">
          <label>名称
            <input value={form.name} maxLength={128}
              onChange={event => patch({ name: event.target.value })}
              aria-label="模板名称" />
          </label>
          <label>步长（秒）
            <input type="number" value={form.stepSeconds} step="any" min={0.1} max={86400}
              onChange={event => patch({ stepSeconds: Number(event.target.value) })}
              aria-label="步长" />
          </label>
          <label>起始时刻
            <input value={form.startTime} placeholder="HH:mm:ss"
              onChange={event => patch({ startTime: event.target.value })}
              aria-label="起始时刻" />
          </label>
          <label>室外模式
            <select value={form.outdoor.mode}
              onChange={event => patch({ outdoor: { ...form.outdoor, mode: event.target.value } })}
              aria-label="室外模式">
              <option value="constant">恒定</option>
              <option value="diurnal">日变化</option>
            </select>
          </label>
          <label>室外温度（℃）
            <input type="number" value={form.outdoor.temperature} step="any"
              onChange={event => patch({ outdoor: { ...form.outdoor, temperature: Number(event.target.value) } })}
              aria-label="室外温度" />
          </label>
          <label>室外光照（lux）
            <input type="number" value={form.outdoor.light} step="any"
              onChange={event => patch({ outdoor: { ...form.outdoor, light: Number(event.target.value) } })}
              aria-label="室外光照" />
          </label>
          <label>室外湿度（%RH）
            <input type="number" value={form.outdoor.humidity} step="any"
              onChange={event => patch({ outdoor: { ...form.outdoor, humidity: Number(event.target.value) } })}
              aria-label="室外湿度" />
          </label>
          <label>室外 CO₂（ppm）
            <input type="number" value={form.outdoor.co2} step="any"
              onChange={event => patch({ outdoor: { ...form.outdoor, co2: Number(event.target.value) } })}
              aria-label="室外二氧化碳" />
          </label>
        </div>
      </div>

      <div className="panel">
        <div className="sectionTitle"><h2>组件与连线</h2>
          <div className="buttons" role="group" aria-label="编辑方式">
            <button className={view === 'canvas' ? 'primary' : ''}
              aria-pressed={view === 'canvas'} onClick={() => setView('canvas')}>画布</button>
            <button className={view === 'table' ? 'primary' : ''}
              aria-pressed={view === 'table'} onClick={() => setView('table')}>表格</button>
          </div>
        </div>
        <p className="muted">
          画布里节点是组件、连线是端口之间的连接；表格里按行填写。两种方式改的是同一份模板 JSON。
        </p>
      </div>

      {view === 'canvas'
        ? <Suspense fallback={<p className="muted">正在加载画布…</p>}>
          <TemplateCanvas form={form} types={types.data ?? []}
            onChange={update => setForm(previous => update(previous))} />
        </Suspense>
        : <>
      <div className="panel">
        <div className="sectionTitle"><h2>组件</h2>
          <button onClick={addComponent} disabled={!types.data?.length}>添加组件</button>
        </div>
        {form.components.length === 0
          ? <p className="empty">还没有组件。模板至少要有一个组件才能发布课次。</p>
          : form.components.map((component, index) => {
            const meta = typeOf(component.type);
            return <div key={index} className="editorRow">
              <div className="row">
                <label className="inline">Id
                  <input value={component.id} className="mono"
                    onChange={event => setComponent(index, { ...component, id: event.target.value })}
                    aria-label={`组件 ${index + 1} 的 Id`} />
                </label>
                <label className="inline">类型
                  <select value={component.type}
                    onChange={event => changeType(index, event.target.value)}
                    aria-label={`组件 ${index + 1} 的类型`}>
                    {(types.data ?? []).map(type => <option key={type.type} value={type.type}>
                      {type.displayName}（{type.type}）
                    </option>)}
                  </select>
                </label>
                <button className="danger"
                  onClick={() => patch({ components: form.components.filter((_, i) => i !== index) })}>
                  删除
                </button>
              </div>
              <ParameterFields
                component={component}
                type={meta}
                onChange={(name, value) => setComponent(index, {
                  ...component,
                  parameters: { ...component.parameters, [name]: value },
                })} />
            </div>;
          })}
      </div>

      <div className="panel">
        <div className="sectionTitle"><h2>连线</h2>
          <button onClick={() => patch({ connections: [...form.connections, { from: '', to: '' }] })}>
            添加连线
          </button>
        </div>
        <p className="muted">连线把一个组件的端口接到另一个组件的端口，格式「组件 Id.端口名」。</p>
        {form.connections.map((connection, index) => <div key={index} className="row">
          <label className="inline">源
            <select value={connection.from}
              onChange={event => setConnection(index, { ...connection, from: event.target.value })}
              aria-label={`连线 ${index + 1} 的源`}>
              <option value="">选择…</option>
              {endpoints.map(endpoint => <option key={endpoint} value={endpoint}>{endpoint}</option>)}
            </select>
          </label>
          <label className="inline">目标
            <select value={connection.to}
              onChange={event => setConnection(index, { ...connection, to: event.target.value })}
              aria-label={`连线 ${index + 1} 的目标`}>
              <option value="">选择…</option>
              {endpoints.map(endpoint => <option key={endpoint} value={endpoint}>{endpoint}</option>)}
            </select>
          </label>
          <button className="danger"
            onClick={() => patch({ connections: form.connections.filter((_, i) => i !== index) })}>
            删除
          </button>
        </div>)}
      </div>

        </>}

      <div className="panel">
        <div className="sectionTitle"><h2>寄存器绑定</h2>
          <button onClick={() => patch({
            bindings: [...form.bindings, { component: '', tag: '', area: 'holding', address: 0, order: 'ABCD', base: 1 }],
          })}>
            添加绑定
          </button>
        </div>
        <p className="muted">绑定决定点位在 Modbus 寄存器里的位置，是学生接线单与点表的依据。</p>
        {form.bindings.map((binding, index) => <div key={index} className="row">
          <label className="inline">组件
            <select value={binding.component}
              onChange={event => setBinding(index, { ...binding, component: event.target.value, tag: '' })}
              aria-label={`绑定 ${index + 1} 的组件`}>
              <option value="">选择…</option>
              {form.components.map(component => <option key={component.id} value={component.id}>{component.id}</option>)}
            </select>
          </label>
          <label className="inline">点位
            <input list={`points-${index}`} value={binding.tag}
              onChange={event => setBinding(index, { ...binding, tag: event.target.value })}
              aria-label={`绑定 ${index + 1} 的点位`} />
            <datalist id={`points-${index}`}>
              {pointsOf(binding.component).map(name => <option key={name} value={name} />)}
            </datalist>
          </label>
          <label className="inline">区域
            <select value={binding.area}
              onChange={event => setBinding(index, { ...binding, area: event.target.value })}
              aria-label={`绑定 ${index + 1} 的区域`}>
              {AREAS.map(area => <option key={area.value} value={area.value}>{area.text}</option>)}
            </select>
          </label>
          <label className="inline">地址
            <input type="number" value={binding.address} min={0} step={1}
              onChange={event => setBinding(index, { ...binding, address: Number(event.target.value) })}
              aria-label={`绑定 ${index + 1} 的地址`} />
          </label>
          <label className="inline">字节序
            <select value={binding.order}
              onChange={event => setBinding(index, { ...binding, order: event.target.value })}
              aria-label={`绑定 ${index + 1} 的字节序`}>
              {BYTE_ORDERS.map(order => <option key={order} value={order}>{order}</option>)}
            </select>
          </label>
          <label className="inline">地址基准
            <select value={String(binding.base)}
              onChange={event => setBinding(index, { ...binding, base: Number(event.target.value) })}
              aria-label={`绑定 ${index + 1} 的地址基准`}>
              <option value="1">40001 记法</option>
              <option value="0">0 基记法</option>
            </select>
          </label>
          <button className="danger"
            onClick={() => patch({ bindings: form.bindings.filter((_, i) => i !== index) })}>
            删除
          </button>
        </div>)}
      </div>

      <div className="panel">
        <div className="sectionTitle"><h2>故障声明</h2>
          <button onClick={() => patch({
            faults: [...form.faults, {
              component: '', tag: '', kind: 'offline',
              startSeconds: 0, endSeconds: null, magnitude: 0, seed: 0,
            }],
          })}>
            添加故障
          </button>
        </div>
        <p className="muted">
          声明式故障随课次快照冻结：学生领取后必然遇到同样的故障，适合做故障排查任务。
        </p>
        {form.faults.map((fault, index) => <div key={index} className="row">
          <label className="inline">组件
            <select value={fault.component}
              onChange={event => setFault(index, { ...fault, component: event.target.value, tag: '' })}
              aria-label={`故障 ${index + 1} 的组件`}>
              <option value="">选择…</option>
              {form.components.map(component => <option key={component.id} value={component.id}>{component.id}</option>)}
            </select>
          </label>
          <label className="inline">点位
            <input list={`fault-points-${index}`} value={fault.tag}
              onChange={event => setFault(index, { ...fault, tag: event.target.value })}
              aria-label={`故障 ${index + 1} 的点位`} />
            <datalist id={`fault-points-${index}`}>
              {pointsOf(fault.component).map(name => <option key={name} value={name} />)}
            </datalist>
          </label>
          <label className="inline">种类
            <select value={fault.kind}
              onChange={event => setFault(index, { ...fault, kind: event.target.value })}
              aria-label={`故障 ${index + 1} 的种类`}>
              {FAULT_KINDS.map(kind => <option key={kind.value} value={kind.value}>{kind.text}</option>)}
            </select>
          </label>
          <label className="inline">生效（秒）
            <input type="number" value={fault.startSeconds} min={0} step="any"
              onChange={event => setFault(index, { ...fault, startSeconds: Number(event.target.value) })}
              aria-label={`故障 ${index + 1} 的生效时刻`} />
          </label>
          <label className="inline">失效（秒）
            <input type="number" value={fault.endSeconds ?? ''} min={0} step="any"
              placeholder="一直"
              onChange={event => setFault(index, {
                ...fault,
                endSeconds: event.target.value === '' ? null : Number(event.target.value),
              })}
              aria-label={`故障 ${index + 1} 的失效时刻`} />
          </label>
          <label className="inline">幅度
            <input type="number" value={fault.magnitude} step="any"
              onChange={event => setFault(index, { ...fault, magnitude: Number(event.target.value) })}
              aria-label={`故障 ${index + 1} 的幅度`} />
          </label>
          <button className="danger"
            onClick={() => patch({ faults: form.faults.filter((_, i) => i !== index) })}>
            删除
          </button>
        </div>)}
      </div>
    </>}
  </section>;
}

/** 生成一个场景内不重复的组件 Id。 */
function uniqueId(components: TemplateComponent[], prefix: string) {
  let index = components.length + 1;
  let id = `${prefix}${index}`;
  const taken = new Set(components.map(item => item.id));
  while (taken.has(id)) {
    index += 1;
    id = `${prefix}${index}`;
  }
  return id;
}
