import { useState } from 'react';
import { Link, useNavigate } from 'react-router';
import { useAuth } from '../../app/auth';
import { useAction, useLoad } from '../../components/common/feedback';
import type { DeviceType, Scene, SceneInstance } from '../../lib/api';
import { JoinPanel } from './SharePanel';

const time = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'medium', timeStyle: 'short' });

/** 室外条件的简短描述。 */
function outdoorText(scene: Scene) {
  const outdoor = scene.outdoor;
  if (!outdoor) return '室外条件未设置';
  if (outdoor.mode === 'diurnal') {
    return `室外日变化 · ${outdoor.humidity}%RH · ${outdoor.co2} ppm`;
  }
  return `室外恒定 ${outdoor.temperature}℃ · ${outdoor.light} lux · ${outdoor.humidity}%RH`;
}

/** 场景卡片：清单摘要、室外条件与故障条数。 */
function SceneCard({ scene, types, mine, onOpen, onRemove }: {
  scene: Scene;
  types: DeviceType[];
  mine: boolean;
  onOpen: (scene: Scene, mode: string) => void;
  onRemove: (scene: Scene) => void;
}) {
  const [mode, setMode] = useState('Independent');
  const total = scene.devices.reduce((sum, item) => sum + item.count, 0);
  const named = scene.devices.reduce(
    (sum, item) => sum + (item.displayNames ?? []).filter(name => name && name.trim()).length, 0);

  return <article className="scene-card">
    <div className="scene-card-head">
      <div className="scene-card-title">
        <h3>{scene.name}</h3>
        <div className="badges">
          {scene.isPublic
            ? <span className="badge signal">公开</span>
            : <span className="badge muted">私有</span>}
          {scene.faults?.length
            ? <span className="badge warn">{scene.faults.length} 条故障</span>
            : null}
        </div>
      </div>
    </div>
    <p className="scene-desc">{scene.description || '（没有填写说明）'}</p>
    <div className="chips">
      {scene.devices.map(item =>
        <span className="chip" key={item.type}>
          <b>{types.find(type => type.type === item.type)?.displayName ?? item.type}</b>
          ×{item.count}
          {item.source === 'Stock' && <em>库存</em>}
        </span>)}
    </div>
    <div className="scene-state ok">
      <span className="mono">{total}</span> 台设备
      {named > 0 && <> · <span className="mono">{named}</span> 台有位置标签</>}
      · <span className="mono">{scene.faults?.length ?? 0}</span> 条剧本故障
      <div style={{ marginTop: 4 }}>{outdoorText(scene)}</div>
    </div>
    <div className="scene-foot">
      <div className="scene-author">
        <span className="sub">{mine ? '我创建的' : scene.ownerId}</span>
        <time className="sub" dateTime={scene.updatedAt}>{time.format(new Date(scene.updatedAt))}</time>
      </div>
      <div className="scene-actions">
        <select className="select" aria-label="使用方式" value={mode}
          onChange={event => setMode(event.target.value)}>
          <option value="Independent">独立副本</option>
          <option value="Shared">共享一份</option>
        </select>
        <button className="btn primary sm" onClick={() => onOpen(scene, mode)}>开实例</button>
        {mine && <>
          <Link className="btn ghost sm" to={`/scenes/${scene.id}/edit`}>编辑</Link>
          <button className="btn ghost sm danger-text" onClick={() => onRemove(scene)}>删除</button>
        </>}
      </div>
    </div>
  </article>;
}

/**
 * 场景库：过程底座加若干种设备，各有不同数量。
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
  const [notice, setNotice] = useState('');

  const catalog = types.data ?? [];
  const mine = (scenes.data ?? []).filter(scene => scene.ownerId === user?.userName);
  const others = (scenes.data ?? []).filter(scene => scene.ownerId !== user?.userName);

  async function open(scene: Scene, mode: string) {
    try {
      const instance = await api.instantiateScene(scene.id, undefined, mode);
      setNotice(`已展开「${instance.name}」，共 ${instance.devices.length} 台设备。`);
      navigate(`/runs/${encodeURIComponent(instance.runId)}`);
    } catch (error) {
      // 多节点：本节点满了（409）时逐个尝试对端节点；全部满或不可达才把原因抛给界面。
      const message = error instanceof Error ? error.message : '';
      if (!message.includes('同时最多运行')) throw error;
      const info = await api.nodeInfo().catch(() => undefined);
      const peers = info?.peers ?? [];
      for (const peer of peers) {
        try {
          const response = await fetch(peer.url.replace(/\/$/, '') + '/api/scenes/' + scene.id + '/instances', {
            method: 'POST',
            credentials: 'include',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ mode }),
          });
          if (response.ok) {
            const instance = await response.json() as SceneInstance;
            setNotice(`本节点已满，已在节点 ${peer.nodeId} 展开「${instance.name}」。`);
            navigate(`/runs/${encodeURIComponent(instance.runId)}`);
            return;
          }
        } catch {
          // 对端不可达：继续尝试下一个。
        }
      }
      throw new Error(peers.length > 0 ? '所有节点都已满或不可达，请稍后再试。' : message);
    }
  }

  async function remove(scene: Scene) {
    await api.deleteScene(scene.id);
    setNotice(`已删除场景「${scene.name}」。`);
    scenes.reload();
  }

  return <section>
    <div className="page-head">
      <div>
        <h2 className="page-title">场景库</h2>
        <p className="page-sub">
          一个场景就是「过程底座 + 室外条件 + 若干种设备，各有不同数量」。
          场景本身不含具体设备：开实例时按清单生成，每台设备有自己的序列号与校准偏差，接线与寄存器地址自动排好。
        </p>
      </div>
      <div className="page-actions">
        <button className="btn ghost" onClick={() => { scenes.reload(); types.reload(); }}>刷新</button>
        <Link className="btn primary" to="/scenes/new">新建场景</Link>
      </div>
    </div>
    {action.error && <div className="callout bad" role="alert">{action.error}</div>}
    {notice && <div className="callout ok" role="status">{notice}</div>}

    <JoinPanel />

    {!scenes.data ? <p className="muted">正在加载场景…</p> : scenes.data.length === 0
      ? <p className="empty">还没有场景。先建一个：选几种设备、各要几台。</p>
      : <div className="od-stack" style={{ '--od-gap': '22px' } as React.CSSProperties}>
        {others.length > 0 && <>
          <div className="section-head">
            <h2 className="section-title">公开场景</h2>
            <span className="section-sub">所有登录用户可见，可用来开实例</span>
          </div>
          <div className="scene-grid">
            {others.map(scene =>
              <SceneCard key={scene.id} scene={scene} types={catalog} mine={false}
                onOpen={(target, mode) => void action.run(() => open(target, mode))}
                onRemove={target => void action.run(() => remove(target))} />)}
          </div>
        </>}
        {mine.length > 0 && <>
          <div className="section-head">
            <h2 className="section-title">我的场景</h2>
            <span className="section-sub">你创建的场景，可编辑与删除</span>
          </div>
          <div className="scene-grid">
            {mine.map(scene =>
              <SceneCard key={scene.id} scene={scene} types={catalog} mine
                onOpen={(target, mode) => void action.run(() => open(target, mode))}
                onRemove={target => void action.run(() => remove(target))} />)}
          </div>
        </>}
      </div>}
  </section>;
}
