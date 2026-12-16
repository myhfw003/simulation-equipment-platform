import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  Background, ConnectionMode, Controls, Handle, MarkerType, MiniMap, Position, ReactFlow, ReactFlowProvider,
  type Connection, type Edge, type Node, type NodeProps,
  type OnEdgesChange, type OnNodesChange,
} from '@xyflow/react';
import '@xyflow/react/dist/style.css';
import dagre from '@dagrejs/dagre';
import type { DeviceType, SceneTemplate, TemplateComponent } from '../../lib/api';
import { ParameterFields, defaultParameters } from './TemplateEditor';

/** 节点的画布尺寸。布局按这个尺寸算，改了要同步改 dagre 的宽高。 */
const NODE_WIDTH = 210;
const NODE_HEIGHT = 96;

/** 组件 Id 的简称。取不到就用类型名推导，避免生成看不懂的 Id。 */
const SHORT_NAMES: Record<string, string> = {
  GreenhouseProcess: 'greenhouse',
  TemperatureProbe: 'probe',
  TempHumiditySensor: 'th',
  Fan: 'fan',
  Heater: 'heater',
  Shade: 'shade',
  SprayValve: 'valve',
  IrrigationValve: 'valve',
  GrowLight: 'light',
};

/**
 * 从类型名推导简称：去掉通用的后缀，首字母小写。
 * LightSensor → light，Co2Sensor → co2。中文名进不了 Id 规则，只能从类型名推。
 */
function shortNameOf(type: string): string {
  const known = SHORT_NAMES[type];
  if (known) return known;
  const trimmed = type.replace(/(Sensor|Actuator|Controller|Probe)$/i, '');
  const derived = trimmed.length > 0 ? trimmed : type;
  return derived.charAt(0).toLowerCase() + derived.slice(1);
}

type CanvasNode = Node<CanvasNodeData, 'component'>;

type CanvasNodeData = {
  component: TemplateComponent;
  meta: DeviceType | undefined;
};

type Selection =
  | { kind: 'node'; id: string }
  | { kind: 'edge'; id: string }
  | null;

/** 「组件 Id.端口名」拆成两段。 */
function splitPort(endpoint: string): [string, string] {
  const index = endpoint.indexOf('.');
  if (index < 0) return [endpoint, ''];
  return [endpoint.slice(0, index), endpoint.slice(index + 1)];
}

/** 生成一个场景内不重复的组件 Id：类型简称 + 最小空闲序号。 */
function uniqueId(components: TemplateComponent[], type: string): string {
  const prefix = shortNameOf(type);
  const taken = new Set(components.map(item => item.id));
  let index = 1;
  while (taken.has(`${prefix}${index}`)) index += 1;
  return `${prefix}${index}`;
}

/**
 * 自动布局：按拓扑分层，上游在上。节点按 Id 升序送入，
 * 同一份模板 JSON 因此永远得到同一张图。
 */
function autoLayout(components: TemplateComponent[], connections: { from: string; to: string }[]) {
  const graph = new dagre.graphlib.Graph().setDefaultEdgeLabel(() => ({}));
  graph.setGraph({ rankdir: 'TB', nodesep: 48, ranksep: 84, marginx: 24, marginy: 24 });
  for (const component of [...components].sort((a, b) => a.id.localeCompare(b.id))) {
    graph.setNode(component.id, { width: NODE_WIDTH, height: NODE_HEIGHT });
  }
  for (const connection of connections) {
    const [from] = splitPort(connection.from);
    const [to] = splitPort(connection.to);
    if (from !== to && graph.hasNode(from) && graph.hasNode(to)) graph.setEdge(from, to);
  }
  dagre.layout(graph);

  const positions: Record<string, { x: number; y: number }> = {};
  for (const component of components) {
    const node = graph.node(component.id);
    positions[component.id] = node
      ? { x: node.x - NODE_WIDTH / 2, y: node.y - NODE_HEIGHT / 2 }
      : { x: 0, y: 0 };
  }
  return positions;
}

/** 组件节点：标题是 Id，副标题是类型显示名，端口挂在上下两侧。 */
function ComponentNode({ data, selected }: NodeProps<CanvasNode>) {
  const ports = data.meta?.ports ?? [];
  const inputs = ports.filter(port => port.direction === 'In');
  const outputs = ports.filter(port => port.direction === 'Out');
  const spread = (count: number, index: number) => `${((index + 1) / (count + 1)) * 100}%`;

  return <div className={'canvasNode' + (selected ? ' sel' : '')}>
    <div className="canvasNodeTitle">{data.component.id}</div>
    <div className="canvasNodeSub">{data.meta?.displayName ?? data.component.type}</div>
    {inputs.map((port, index) => <Handle key={port.name} id={port.name} type="target"
      position={Position.Top} style={{ left: spread(inputs.length, index) }}
      title={`输入 ${port.name}`} />)}
    {outputs.map((port, index) => <Handle key={port.name} id={port.name} type="source"
      position={Position.Bottom} style={{ left: spread(outputs.length, index) }}
      title={`输出 ${port.name}`} />)}
  </div>;
}

const nodeTypes = { component: ComponentNode };

type Props = {
  form: SceneTemplate;
  types: DeviceType[];
  onChange: (update: (previous: SceneTemplate) => SceneTemplate) => void;
};

/**
 * 场景模板的画布视图：节点是组件，连线是端口之间的连接。
 *
 * 位置不写进模板 JSON（同一份 JSON 在不同人手里布局一致），
 * 模板 JSON 仍是唯一真源，后端构建场景时做权威校验。
 */
export function TemplateCanvas({ form, types, onChange }: Props) {
  const [selection, setSelection] = useState<Selection>(null);
  const [notice, setNotice] = useState('');
  /** 手动拖过的位置。存本地，不落模板。 */
  const [moved, setMoved] = useState<Record<string, { x: number; y: number }>>({});
  const undoStack = useRef<SceneTemplate[]>([]);
  const [undoDepth, setUndoDepth] = useState(0);
  const formRef = useRef(form);
  formRef.current = form;

  const typeOf = useCallback(
    (type: string) => types.find(item => item.type === type),
    [types]);

  const layout = useMemo(
    () => autoLayout(form.components, form.connections),
    [form.components, form.connections]);

  const nodes = useMemo<CanvasNode[]>(() => form.components.map(component => ({
    id: component.id,
    type: 'component',
    position: moved[component.id] ?? layout[component.id] ?? { x: 0, y: 0 },
    data: { component, meta: typeOf(component.type) },
    selected: selection?.kind === 'node' && selection.id === component.id,
  })), [form.components, layout, moved, selection, typeOf]);

  const edges = useMemo<Edge[]>(() => form.connections.map(connection => {
    const [source, sourceHandle] = splitPort(connection.from);
    const [target, targetHandle] = splitPort(connection.to);
    return {
      id: `${connection.from}->${connection.to}`,
      source,
      sourceHandle,
      target,
      targetHandle,
      label: `${sourceHandle} → ${targetHandle}`,
      markerEnd: { type: MarkerType.ArrowClosed },
      selected: selection?.kind === 'edge' && selection.id === `${connection.from}->${connection.to}`,
    };
  }), [form.connections, selection]);

  const pushUndo = useCallback(() => {
    const snapshot = formRef.current;
    undoStack.current = [...undoStack.current, {
      ...snapshot,
      components: [...snapshot.components],
      connections: [...snapshot.connections],
      bindings: [...snapshot.bindings],
      faults: [...snapshot.faults],
    }].slice(-50);
    setUndoDepth(undoStack.current.length);
  }, []);

  const undo = useCallback(() => {
    const stack = undoStack.current;
    if (!stack.length) return;
    const last = stack[stack.length - 1];
    undoStack.current = stack.slice(0, -1);
    setUndoDepth(undoStack.current.length);
    onChange(() => last);
    setNotice('已撤销上一步。');
  }, [onChange]);

  useEffect(() => {
    function onKeyDown(event: KeyboardEvent) {
      if (!(event.ctrlKey || event.metaKey) || event.key.toLowerCase() !== 'z') return;
      const target = event.target as HTMLElement | null;
      if (target && (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA')) return;
      event.preventDefault();
      undo();
    }
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [undo]);

  function addComponent(type: string) {
    const meta = typeOf(type);
    pushUndo();
    const id = uniqueId(formRef.current.components, type);
    onChange(previous => ({
      ...previous,
      components: [...previous.components, { id, type, parameters: defaultParameters(meta!) }],
    }));
    setSelection({ kind: 'node', id });
    setNotice(meta?.isLegacy
      ? `已添加组件 ${id}。这个类型名是旧名，新模板请改用当前类型名。`
      : `已添加组件 ${id}。`);
  }

  function removeComponents(ids: string[]) {
    const removed = new Set(ids);
    const snapshot = formRef.current;
    const bindings = snapshot.bindings.filter(binding => removed.has(binding.component)).length;
    const faults = snapshot.faults.filter(fault => removed.has(fault.component)).length;
    pushUndo();
    onChange(previous => ({
      ...previous,
      components: previous.components.filter(component => !removed.has(component.id)),
      connections: previous.connections.filter(connection => {
        const [from] = splitPort(connection.from);
        const [to] = splitPort(connection.to);
        return !removed.has(from) && !removed.has(to);
      }),
      bindings: previous.bindings.filter(binding => !removed.has(binding.component)),
      faults: previous.faults.filter(fault => !removed.has(fault.component)),
    }));
    setSelection(null);
    const parts = [`已删除 ${ids.length} 个组件`];
    if (bindings) parts.push(`同时删除 ${bindings} 条寄存器绑定`);
    if (faults) parts.push(`同时删除 ${faults} 条故障声明`);
    setNotice(`${parts.join('，')}。`);
  }

  /** 改 Id：连线与绑定、故障里的引用要一起改，否则模板校验会失败。 */
  function renameComponent(oldId: string, newId: string) {
    if (!newId.trim() || newId === oldId) return;
    pushUndo();
    onChange(previous => {
      const rewrite = (endpoint: string) => {
        const [id, port] = splitPort(endpoint);
        return id === oldId ? `${newId.trim()}.${port}` : endpoint;
      };
      return {
        ...previous,
        components: previous.components.map(component =>
          component.id === oldId ? { ...component, id: newId.trim() } : component),
        connections: previous.connections.map(connection => ({
          from: rewrite(connection.from), to: rewrite(connection.to),
        })),
        bindings: previous.bindings.map(binding =>
          binding.component === oldId ? { ...binding, component: newId.trim() } : binding),
        faults: previous.faults.map(fault =>
          fault.component === oldId ? { ...fault, component: newId.trim() } : fault),
      };
    });
    setSelection({ kind: 'node', id: newId.trim() });
    setNotice(`组件已改名为 ${newId.trim()}，引用同步更新。`);
  }

  /** 换类型：参数要换，旧类型上不存在的端口连线要丢掉。 */
  function changeType(componentId: string, type: string) {
    const meta = typeOf(type);
    pushUndo();
    onChange(previous => {
      const ports = new Set((meta?.ports ?? []).map(port => port.name));
      const keep = (endpoint: string) => {
        const [id, port] = splitPort(endpoint);
        return id !== componentId || ports.has(port);
      };
      return {
        ...previous,
        components: previous.components.map(component => component.id === componentId
          ? { ...component, type, parameters: defaultParameters(meta!) }
          : component),
        connections: previous.connections.filter(connection =>
          keep(connection.from) && keep(connection.to)),
      };
    });
    setNotice(`已换成 ${type}，参数与连线已同步。`);
  }

  const onNodesChange = useCallback<OnNodesChange<CanvasNode>>(changes => {
    const list = changes.toArray();
    // 位置：拖动结束时记下（只留在本地，不写进模板）。
    const finished = list.filter(change =>
      change.type === 'position' && change.dragging === false && change.position !== undefined);
    if (finished.length) {
      setMoved(previous => {
        const next = { ...previous };
        for (const change of finished) {
          if (change.type !== 'position' || !change.position) continue;
          next[change.id] = change.position;
        }
        return next;
      });
    }

    const removals = list.filter(change => change.type === 'remove');
    if (removals.length) removeComponents(removals.map(change => change.id));
  }, [removeComponents]);

  const onEdgesChange = useCallback<OnEdgesChange<Edge>>(changes => {
    const removals = changes.toArray().filter(change => change.type === 'remove');
    if (!removals.length) return;
    const ids = new Set(removals.map(change => change.id));
    pushUndo();
    onChange(previous => ({
      ...previous,
      connections: previous.connections.filter(connection =>
        !ids.has(`${connection.from}->${connection.to}`)),
    }));
    setSelection(null);
  }, [onChange, pushUndo]);

  const onConnect = useCallback((connection: Connection) => {
    const source = connection.source;
    const target = connection.target;
    const sourceHandle = connection.sourceHandle;
    const targetHandle = connection.targetHandle;
    if (!sourceHandle || !targetHandle) return;
    if (source === target) {
      setNotice('不能把组件连到自己。');
      return;
    }

    const sourcePort = typeOf(formRef.current.components.find(item => item.id === source)?.type ?? '')
      ?.ports.find(port => port.name === sourceHandle);
    const targetPort = typeOf(formRef.current.components.find(item => item.id === target)?.type ?? '')
      ?.ports.find(port => port.name === targetHandle);
    if (!sourcePort || !targetPort) return;
    if (sourcePort.direction !== 'Out') {
      setNotice('连线从输出端口出发，起点不能是输入端口。');
      return;
    }
    if (targetPort.direction !== 'In') {
      setNotice('连线接到输入端口，终点不能是输出端口。');
      return;
    }

    const from = `${source}.${sourceHandle}`;
    const to = `${target}.${targetHandle}`;
    if (formRef.current.connections.some(item => item.from === from && item.to === to)) {
      setNotice('这条连线已经有了。');
      return;
    }

    // 一个输入端口只接一条线：再连就替换，并说明替换了谁。
    const replaced = formRef.current.connections.find(item => item.to === to);
    pushUndo();
    onChange(previous => ({
      ...previous,
      connections: [...previous.connections.filter(item => item !== replaced), { from, to }],
    }));
    setNotice(replaced
      ? `输入端口 ${to} 原有连线，已替换为新连线。`
      : `已连接 ${from} → ${to}。`);
  }, [onChange, pushUndo, typeOf]);

  const selectedComponent = selection?.kind === 'node'
    ? form.components.find(component => component.id === selection.id)
    : undefined;
  const selectedConnection = selection?.kind === 'edge'
    ? form.connections.find(connection => `${connection.from}->${connection.to}` === selection.id)
    : undefined;

  const categories = useMemo(() => {
    const groups = new Map<string, DeviceType[]>();
    for (const type of types) {
      const list = groups.get(type.category) ?? [];
      list.push(type);
      groups.set(type.category, list);
    }
    return [...groups.entries()];
  }, [types]);

  return <div className="canvasLayout">
    <aside className="canvasPalette">
      <h3>设备</h3>
      <p className="muted">点一下加到画布上。</p>
      {categories.map(([category, list]) => <div key={category}>
        <h4>{category}</h4>
        {list.map(type => <button key={type.type} className="plain"
          onClick={() => addComponent(type.type)}>
          {type.displayName}
          {type.isLegacy && <small className="muted"> （旧名）</small>}
        </button>)}
      </div>)}
    </aside>

    <div className="canvasStage">
      <div className="canvasToolbar">
        <span className="muted">{form.components.length} 个组件 · {form.connections.length} 条连线</span>
        <div className="buttons">
          <button onClick={undo} disabled={undoDepth === 0}>撤销（{undoDepth}）</button>
          <button onClick={() => { setMoved({}); setNotice('已按拓扑重新布局。'); }}>重新布局</button>
        </div>
      </div>
      {notice && <p className="canvasNotice" role="status">{notice}</p>}
      <ReactFlowProvider>
        {/* React Flow 的根节点高度写死成 100%，外层要有确定高度，否则画布会塌成 0。 */}
        <div className="canvasSurface">
          <ReactFlow
            nodes={nodes}
            edges={edges}
            nodeTypes={nodeTypes}
            onNodesChange={onNodesChange}
            onEdgesChange={onEdgesChange}
            onConnect={onConnect}
            onNodeClick={(_, node) => setSelection({ kind: 'node', id: node.id })}
            onEdgeClick={(_, edge) => setSelection({ kind: 'edge', id: edge.id })}
            onPaneClick={() => setSelection(null)}
            /* 严格模式：必须落在端口上才连。宽松模式会把落在错误端口的拖拽
               吸附到附近可用的输入端口，画出教师没打算画的线。 */
            connectionMode={ConnectionMode.Strict}
            fitView
            proOptions={{ hideAttribution: true }}>
            <Background />
            <Controls />
            <MiniMap pannable zoomable />
          </ReactFlow>
        </div>
      </ReactFlowProvider>
    </div>

    <aside className="canvasInspector">
      {selectedComponent && <ComponentInspector
        component={selectedComponent}
        meta={typeOf(selectedComponent.type)}
        types={types}
        onRename={(value) => renameComponent(selectedComponent.id, value)}
        onType={(value) => changeType(selectedComponent.id, value)}
        onParameter={(name, value) => onChange(previous => ({
          ...previous,
          components: previous.components.map(component => component.id === selectedComponent.id
            ? { ...component, parameters: { ...component.parameters, [name]: value } }
            : component),
        }))}
        onDelete={() => removeComponents([selectedComponent.id])} />}
      {selectedConnection && <div>
        <h3>连线</h3>
        <p><code>{selectedConnection.from}</code> → <code>{selectedConnection.to}</code></p>
        <button className="danger" onClick={() => {
          pushUndo();
          onChange(previous => ({
            ...previous,
            connections: previous.connections.filter(item => item !== selectedConnection),
          }));
          setSelection(null);
          setNotice('已删除连线。');
        }}>删除连线</button>
      </div>}
      {!selectedComponent && !selectedConnection && <div>
        <h3>属性</h3>
        <p className="muted">
          选中节点看参数，选中连线看端点。<br />
          连线从输出端口拉向输入端口，一个输入端口只接一条线。<br />
          删除节点会一并删掉它的连线、绑定与故障声明。
        </p>
      </div>}
    </aside>
  </div>;
}

/** 选中组件后的属性面板：Id、类型与参数。 */
function ComponentInspector({ component, meta, types, onRename, onType, onParameter, onDelete }: {
  component: TemplateComponent;
  meta: DeviceType | undefined;
  types: DeviceType[];
  onRename: (value: string) => void;
  onType: (value: string) => void;
  onParameter: (name: string, value: number) => void;
  onDelete: () => void;
}) {
  const [id, setId] = useState(component.id);
  useEffect(() => setId(component.id), [component.id]);

  return <div>
    <h3>组件</h3>
    <label>Id
      <input value={id} className="mono"
        onChange={event => setId(event.target.value)}
        onBlur={() => onRename(id)}
        onKeyDown={event => { if (event.key === 'Enter') event.currentTarget.blur(); }}
        aria-label="组件 Id" />
    </label>
    <p className="muted">改名后，连线、绑定与故障里的引用会一起更新。</p>
    <label>类型
      <select value={component.type} onChange={event => onType(event.target.value)}
        aria-label="组件类型">
        {types.map(type => <option key={type.type} value={type.type}>
          {type.displayName}（{type.type}{type.isLegacy ? '，旧名' : ''}）
        </option>)}
      </select>
    </label>
    {meta?.isLegacy && <p className="warning">
      该组件用的是旧类型名 {component.type}。改成当前类型名不影响已有连线：两者端口相同。
    </p>}
    <ParameterFields component={component} type={meta} onChange={onParameter} />
    <button className="danger" onClick={onDelete}>删除组件</button>
  </div>;
}
