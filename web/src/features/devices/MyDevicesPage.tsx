import { useMemo, useState } from 'react';
import { Link } from 'react-router';
import { useAuth } from '../../app/auth';
import { useAction, useLoad } from '../../components/common/feedback';
import { Icon } from '../../components/common/Icon';
import type { ConnectionGuide, DeviceType, MyDevice } from '../../lib/api';
import { GuidePanel } from './GuidePanel';

/** 一台设备：身份、站号与点表。 */
function DeviceCard({ device, typeName }: { device: MyDevice; typeName: string }) {
  return <article className="dev-card">
    <div className="dev-head">
      <span className="comp-ico"><Icon name="chip" /></span>
      <div className="dev-title">
        <b>{device.displayName || typeName}</b>
        <span className="sub mono">{device.serialNumber} · {device.model || '—'}</span>
      </div>
      <span className={'badge ' + (device.shared ? 'muted' : 'ok')}>
        站号 {device.unitId}{device.shared ? ' · 只读' : ''}
      </span>
    </div>

    {device.shared && <p className="dev-note sub">
      共享设备：所有学生都能连，但只能读。需要写入请找老师换成自己的设备。
    </p>}

    {device.points.length > 0 && <div className="dev-lines">
      {device.points.map(point => <div className="dev-line" key={point.tagName}>
        <span className="mono" style={{ color: 'var(--signal)', minWidth: 52 }}>
          {point.displayAddress}
        </span>
        <span>{point.displayName}</span>
        {point.unit && <span className="sub">{point.unit}</span>}
        <span className="badge muted">{point.access === 'Read' ? '只读' : '可写'}</span>
      </div>)}
    </div>}

    <div className="dev-foot">
      <span className="sub">{device.points.length} 个点位</span>
      <Link className="link sub" to="/devices">查看设备目录</Link>
    </div>
  </article>;
}

/**
 * 我的设备：分给我的那几台，以及共享池里的那几台。
 *
 * 自己的设备占站号 1，可以读写；共享设备占站号 248，只读。
 * 下面给出连接地址与可直接照抄的客户端代码。
 */
export function MyDevicesPage() {
  const { api } = useAuth();
  const devices = useLoad(api.myDevices);
  const runs = useLoad(() => api.runs());
  const types = useLoad(api.deviceTypes);
  const action = useAction();
  const [runId, setRunId] = useState('');
  const [guide, setGuide] = useState<ConnectionGuide>();

  async function loadGuide(id: string) {
    if (!id) {
      setGuide(undefined);
      return;
    }
    setGuide(await api.guide(id));
  }

  const list = devices.data ?? [];
  const personal = list.filter(device => !device.shared);
  const shared = list.filter(device => device.shared);

  const typeNameOf = useMemo(() => {
    const catalog = new Map((types.data ?? []).map((item: DeviceType) => [item.type, item.displayName]));
    return (type: string) => catalog.get(type) ?? type;
  }, [types.data]);

  const coveredTypes = new Set(personal.map(device => device.type)).size;

  return <section className="page">
    <div className="page-head">
      <div>
        <h2 className="page-title">我的设备</h2>
        <p className="page-sub">
          这里列出教师指派给你的实体设备母本。开实例时若场景引用「库存」设备，
          会按序列号顺序取用母本，并复制它的校准偏差与噪声种子。
        </p>
      </div>
      <div className="page-actions">
        <Link className="btn ghost" to="/devices"><Icon name="book" /><span>设备目录</span></Link>
      </div>
    </div>

    {action.error && <div className="callout bad" role="alert">{action.error}</div>}

    <div className="stat-row">
      <div className="stat-card">
        <div className="stat-label">已指派给我</div>
        <div className="stat-value mono">{personal.length}</div>
        <div className="stat-sub">来自设备库，由教师或管理员指派</div>
      </div>
      <div className="stat-card">
        <div className="stat-label">覆盖设备类型</div>
        <div className="stat-value mono">{coveredTypes}</div>
        <div className="stat-sub">不同型号的母本数量</div>
      </div>
      <div className="stat-card">
        <div className="stat-label">共享池设备</div>
        <div className="stat-value mono">{shared.length}</div>
        <div className="stat-sub">只读共享，任何人的实例都可取用</div>
      </div>
      <div className="stat-card">
        <div className="stat-label">可写点位</div>
        <div className="stat-value mono">
          {personal.reduce((sum, device) => sum + device.points.filter(point => point.access !== 'Read').length, 0)}
        </div>
        <div className="stat-sub">自己设备上能写的点位数</div>
      </div>
    </div>

    <div className="callout info">
      <b>怎么用：</b>自己不需要手动挑选序列号——在场景设备组里把来源设为「库存」，再开实例，
      系统会自动取用。校准偏差、噪声种子等都固化在母本上，要调整请联系教师。
    </div>

    <section className="scene-section">
      <div className="section-head">
        <h3 className="section-title">指派给我的设备</h3>
        <span className="section-sub">{personal.length} 台</span>
      </div>
      {personal.length === 0 ? <div className="empty">
        <div className="empty-title">还没有设备指派给你</div>
        <div className="empty-sub">
          教师或管理员在「设备库」里把设备指派给你之后，会出现在这里。
          没有库存设备也不影响开实例——场景里的设备默认由系统生成。
        </div>
        <div className="empty-act">
          <Link className="btn primary" to="/scenes">去场景库</Link>
        </div>
      </div> : <div className="dev-grid">
        {personal.map(device =>
          <DeviceCard key={device.instanceId} device={device} typeName={typeNameOf(device.type)} />)}
      </div>}
    </section>

    <section className="scene-section">
      <div className="section-head">
        <h3 className="section-title">共享池设备</h3>
        <span className="section-sub">只读 · {shared.length} 台</span>
      </div>
      {shared.length === 0 ? <div className="empty sm">
        <div className="empty-title">共享池里暂时没有设备</div>
      </div> : <div className="dev-grid">
        {shared.map(device =>
          <DeviceCard key={device.instanceId} device={device} typeName={typeNameOf(device.type)} />)}
      </div>}
    </section>

    <section className="panel">
      <div className="panel-head"><h3 className="panel-title">连接指南</h3></div>
      <div className="panel-body">
        <div className="toolbar">
          <select className="select" value={runId} aria-label="选择实验实例"
            onChange={event => {
              setRunId(event.target.value);
              void action.run(() => loadGuide(event.target.value));
            }}>
            <option value="">选择一个实验实例…</option>
            {(runs.data ?? []).map(run =>
              <option key={run.id} value={run.id}>{run.name}（{run.state}）</option>)}
          </select>
          <span className="sub">选了实例之后，这里给出连接地址、站号与可照抄的客户端代码。</span>
        </div>
        {guide && <GuidePanel guide={guide} />}
      </div>
    </section>
  </section>;
}
