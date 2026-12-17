import { useState } from 'react';
import { useNavigate } from 'react-router';
import { useAuth } from '../../app/auth';
import { Loading, useAction, useLoad } from '../../components/common/feedback';
import type { DeviceType, Scene, SceneDeviceItem } from '../../lib/api';
import { JoinPanel } from './SharePanel';

/** 清单里的一行：一种设备，有几台，从哪儿来。 */
interface Draft {
  type: string;
  count: number;
  source: string;
}

const SOURCE_LABEL: Record<string, string> = {
  Generated: '现场生成',
  Stock: '取自库存',
};

/** 设备清单的可编辑表格。加行、改数量、删行。 */
function ManifestEditor({ types, draft, onChange }: {
  types: DeviceType[];
  draft: Draft[];
  onChange: (next: Draft[]) => void;
}) {
  function update(index: number, patch: Partial<Draft>) {
    onChange(draft.map((item, position) => position === index ? { ...item, ...patch } : item));
  }

  return <div className="stack">
    {draft.map((item, index) =>
      <div className="row" key={index}>
        <select value={item.type} aria-label="设备类型"
          onChange={event => update(index, { type: event.target.value })}>
          <option value="">选择设备类型…</option>
          {types.map(type =>
            <option key={type.type} value={type.type}>
              {type.displayName}{type.model ? `（${type.model}）` : ''}
            </option>)}
        </select>
        <label className="mapping">数量
          <input type="number" min={1} max={200} value={item.count}
            aria-label="数量"
            onChange={event => update(index, { count: Number(event.target.value) })} />
        </label>
        <select value={item.source} aria-label="设备来源"
          onChange={event => update(index, { source: event.target.value })}>
          <option value="Generated">现场生成</option>
          <option value="Stock">取自库存</option>
        </select>
        <button className="plain" onClick={() => onChange(draft.filter((_, position) => position !== index))}>
          去掉这一种
        </button>
      </div>)}
    <div className="buttons">
      <button onClick={() => onChange([...draft, { type: '', count: 1, source: 'Generated' }])}>加一种设备</button>
      {draft.length === 0 && <small className="muted">场景里至少要有一种设备。</small>}
    </div>
  </div>;
}

/** 场景卡片：清单摘要与「开一个实例」。 */
function SceneCard({ scene, types, mine, onOpen, onEdit, onRemove }: {
  scene: Scene;
  types: DeviceType[];
  mine: boolean;
  onOpen: (scene: Scene, mode: string) => void;
  onEdit: (scene: Scene) => void;
  onRemove: (scene: Scene) => void;
}) {
  const [mode, setMode] = useState('Independent');
  const name = (type: string) => types.find(item => item.type === type)?.displayName ?? type;
  const total = scene.devices.reduce((sum, item) => sum + item.count, 0);

  return <article className="panel">
    <div className="sectionTitle">
      <h2>{scene.name}</h2>
      <span className="muted">{total} 台设备</span>
    </div>
    <div className="meta">
      {scene.isPublic
        ? <span className="version">场景库公开</span>
        : <span className="muted">私有</span>}
      {!mine && <small>作者 {scene.ownerId}</small>}
    </div>
    {scene.description && <p className="muted">{scene.description}</p>}
    <ul className="plainList">
      {scene.devices.map(item =>
        <li key={item.type}>
          <strong>{name(item.type)}</strong>
          <span className="muted">× {item.count}</span>
          <small className="muted">{SOURCE_LABEL[item.source ?? 'Generated'] ?? item.source}</small>
        </li>)}
    </ul>
    <div className="buttons">
      <select value={mode} aria-label="使用方式" onChange={event => setMode(event.target.value)}>
        <option value="Independent">独立副本（各开各的，互不干扰）</option>
        <option value="Shared">共享一份（多人连同一套）</option>
      </select>
      <button className="primary" onClick={() => onOpen(scene, mode)}>开一个实例</button>
      {mine && <>
        <button className="plain" onClick={() => onEdit(scene)}>修改</button>
        <button className="plain" onClick={() => onRemove(scene)}>删除</button>
      </>}
    </div>
  </article>;
}

/**
 * 场景：过程底座加若干种设备，各有不同数量。
 *
 * 场景本身是清单，不含具体设备。开实例时按清单生成设备，每台有自己的序列号与校准偏差，
 * 再按端子表接到过程对象上，自动排好寄存器地址。
 */
export function ScenesPage() {
  const { api, user } = useAuth();
  const navigate = useNavigate();
  const scenes = useLoad(api.scenes);
  const types = useLoad(api.deviceTypes);
  const action = useAction();

  // 编辑中的场景：0 表示新建，其余是场景 Id。
  const [editingId, setEditingId] = useState(0);
  const [editing, setEditing] = useState(false);
  const [isPublic, setIsPublic] = useState(false);
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [draft, setDraft] = useState<Draft[]>([]);
  const [notice, setNotice] = useState('');

  const catalog = types.data ?? [];
  const mine = (scenes.data ?? []).filter(scene => scene.ownerId === user?.userName);
  const others = (scenes.data ?? []).filter(scene => scene.ownerId !== user?.userName);

  function startNew() {
    setEditingId(0);
    setEditing(true);
    setName('');
    setDescription('');
    setIsPublic(false);
    setDraft([{ type: '', count: 1, source: 'Generated' }]);
  }

  function startEdit(scene: Scene) {
    setEditingId(scene.id);
    setEditing(true);
    setName(scene.name);
    setDescription(scene.description);
    setIsPublic(scene.isPublic);
    setDraft(scene.devices.map(item => ({
      type: item.type, count: item.count, source: item.source ?? 'Generated',
    })));
  }

  async function save() {
    if (!name.trim()) throw new Error('场景要有名字。');
    const devices: SceneDeviceItem[] = draft
      .filter(item => item.type && item.count > 0)
      .map(item => ({ type: item.type, count: item.count, source: item.source ?? 'Generated' }));
    if (!devices.length) throw new Error('场景里至少要有一种设备。');
    await api.saveScene({ name, description, devices, isPublic }, editingId || undefined);
    setEditing(false);
    setNotice('场景已保存。开一个实例就能连上去。');
    scenes.reload();
  }

  async function open(scene: Scene, mode: string) {
    const instance = await api.instantiateScene(scene.id, undefined, mode);
    setNotice(`已展开「${instance.name}」，共 ${instance.devices.length} 台设备。`);
    navigate(`/runs/${encodeURIComponent(instance.runId)}`);
  }

  async function remove(scene: Scene) {
    await api.deleteScene(scene.id);
    setNotice(`已删除场景「${scene.name}」。`);
    scenes.reload();
  }

  return <section>
    <div className="sectionTitle">
      <h1>场景</h1>
      <div className="buttons">
        <button className="plain" onClick={() => { scenes.reload(); types.reload(); }}>刷新</button>
        <button className="primary" onClick={startNew}>新建场景</button>
      </div>
    </div>
    <p className="muted">
      一个场景就是「过程底座 + 若干种设备，各有不同数量」。场景本身不含具体设备：
      开实例时按清单生成，每台设备有自己的序列号与校准偏差，接线与寄存器地址自动排好。
    </p>
    {action.error && <p role="alert">{action.error}</p>}
    {notice && <p className="success">{notice}</p>}

    {editing && <div className="panel">
      <h2>{editingId ? '修改场景' : '新建场景'}</h2>
      <div className="stack">
        <label>场景名称
          <input value={name} onChange={event => setName(event.target.value)} />
        </label>
        <label>用途说明
          <input value={description} onChange={event => setDescription(event.target.value)} />
        </label>
        <label className="inline">
          <input type="checkbox" checked={isPublic}
            onChange={event => setIsPublic(event.target.checked)} />
          公开到场景库（人人可展开，只有你能改）
        </label>
        <div>
          <h3>设备清单</h3>
          <ManifestEditor types={catalog} draft={draft} onChange={setDraft} />
        </div>
        <div className="buttons">
          <button className="primary" disabled={action.pending}
            onClick={() => void action.run(save)}>保存</button>
          <button onClick={() => setEditing(false)}>取消</button>
        </div>
      </div>
    </div>}

    <JoinPanel />

    {!scenes.data ? <Loading {...scenes} /> : scenes.data.length === 0
      ? <p className="empty">还没有场景。先建一个：选几种设备、各要几台。</p>
      : <div className="stack">
        {mine.length > 0 && <>
          <h2 className="groupTitle">我的场景</h2>
          <div className="cards">
            {mine.map(scene =>
              <SceneCard key={scene.id} scene={scene} types={catalog} mine
                onOpen={(target, mode) => void action.run(() => open(target, mode))}
                onEdit={startEdit}
                onRemove={target => void action.run(() => remove(target))} />)}
          </div>
        </>}
        {others.length > 0 && <>
          <h2 className="groupTitle">场景库</h2>
          <p className="muted">别人公开的场景：可以直接开实例，不能改。</p>
          <div className="cards">
            {others.map(scene =>
              <SceneCard key={scene.id} scene={scene} types={catalog} mine={false}
                onOpen={(target, mode) => void action.run(() => open(target, mode))}
                onEdit={startEdit}
                onRemove={target => void action.run(() => remove(target))} />)}
          </div>
        </>}
      </div>}
  </section>;
}
