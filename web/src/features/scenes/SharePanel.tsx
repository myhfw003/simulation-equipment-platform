import { useState } from 'react';
import { useAuth } from '../../app/auth';
import { useAction, useLoad } from '../../components/common/feedback';

/**
 * 共享实例的面板：参与者名单与邀请码。
 *
 * 只有共享实例才有这个面板。创建者可以生成邀请码（明文只显示一次），
 * 参与者凭码加入后与创建者同权。
 */
export function SharePanel({ runId }: { runId: string }) {
  const { api, user } = useAuth();
  const instances = useLoad(api.sceneInstances);
  const action = useAction();
  const [code, setCode] = useState('');

  const instance = (instances.data ?? []).find(item => item.runId === runId);
  if (!instances.data) return null;
  if (!instance) return null;
  if (instance.mode !== 'Shared') return null;

  const owner = instance.ownerId === user?.userName;

  async function invite() {
    const result = await api.inviteSceneInstance(instance!.id);
    setCode(result.code);
  }

  return <section className="panel">
    <div className="panel-head">
      <h3 className="panel-title">共享实例</h3>
      <span className="sub">参与者 {instance.participants.length + 1} 人（含创建者）</span>
    </div>
    <div className="panel-body">
      <p className="page-sub">
        这个实例是共享的：参与者与创建者同权——都能取连接信息、都能读写设备、都能停实例。
        邀请码只显示这一次，丢了就重新生成。
      </p>
      <div className="roster" style={{ marginTop: 10 }}>
        <div className="roster-row">
          <span className="avatar sm">{(instance.ownerId || '?').slice(0, 1).toUpperCase()}</span>
          <div className="roster-meta">
            <b>{instance.ownerId}</b>
            <span className="mono">创建者</span>
          </div>
        </div>
        {instance.participants.map(participant =>
          <div className="roster-row" key={participant.userName}>
            <span className="avatar sm">{(participant.displayName || participant.userName).slice(0, 1)}</span>
            <div className="roster-meta">
              <b>{participant.displayName || participant.userName}</b>
              <span className="mono">{participant.userName}</span>
            </div>
          </div>)}
      </div>
      {owner && <div className="row-actions" style={{ marginTop: 12 }}>
        <button className="btn ghost" disabled={action.pending} onClick={() => void action.run(invite)}>
          {action.pending ? '生成中…' : '生成邀请码'}
        </button>
      </div>}
      {code && <div className="secret" style={{ marginTop: 12 }}>
        <small>邀请码：交给要加入的人</small>
        <div><code>{code}</code></div>
      </div>}
      {action.error && <div className="err-text" role="alert">{action.error}</div>}
    </div>
  </section>;
}

/** 用邀请码加入共享实例。加入后直接跳到实例页。 */
export function JoinPanel() {
  const { api } = useAuth();
  const action = useAction();
  const [code, setCode] = useState('');
  const [joined, setJoined] = useState<string>();

  async function join() {
    if (!code.trim()) throw new Error('请填写邀请码。');
    const instance = await api.joinSceneInstance(code.trim());
    setJoined(instance.runId);
  }

  return <section className="panel">
    <div className="panel-head"><h3 className="panel-title">用邀请码加入共享实例</h3></div>
    <div className="panel-body">
      <p className="page-sub">
        别人给你一个共享实例的邀请码，填在这里就能进去：地址、点表、凭据都跟创建者一样。
      </p>
      <div className="form-grid cols-2" style={{ marginTop: 10 }}>
        <label className="field">
          <span className="label">邀请码</span>
          <input className="input mono" value={code} aria-label="邀请码" placeholder="例如 ZNFJHC963F"
            onChange={event => setCode(event.target.value)} />
        </label>
        <div className="field">
          <span className="label">操作</span>
          <button className="btn primary" disabled={action.pending}
            onClick={() => void action.run(join)}>{action.pending ? '加入中…' : '加入'}</button>
        </div>
      </div>
      {action.error && <div className="err-text" role="alert">{action.error}</div>}
      {joined && <div className="callout ok" role="status">已加入。刷新页面就能在「实例」里看到它。</div>}
    </div>
  </section>;
}
