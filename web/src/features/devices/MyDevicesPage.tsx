import { useState } from 'react';
import { useAuth } from '../../app/auth';
import { Loading, useAction, useLoad } from '../../components/common/feedback';
import type { ConnectionGuide, MyDevice } from '../../lib/api';

/** 点表的一行。地址列写学生看到的那套记法。 */
function PointTable({ device }: { device: MyDevice }) {
  if (!device.points.length) {
    return <p className="muted">这台设备没有映射到寄存器。</p>;
  }

  return <table className="tags">
    <thead><tr><th>地址</th><th>点名</th><th>单位</th><th>类型</th><th>读写</th></tr></thead>
    <tbody>
      {device.points.map(point => <tr key={point.componentId + point.tagName}>
        <td className="mono"><code>{point.displayAddress}</code></td>
        <td>{point.displayName}<small className="muted"> {point.tagName}</small></td>
        <td>{point.unit || '—'}</td>
        <td className="mono">{point.dataType}</td>
        <td>{point.access === 'Read' ? '只读' : '可写'}</td>
      </tr>)}
    </tbody>
  </table>;
}

/** 一台设备：站号、身份与点表。 */
function DeviceCard({ device }: { device: MyDevice }) {
  return <article className="panel">
    <div className="sectionTitle">
      <h2>{device.displayName}</h2>
      <span className="state on">站号 {device.unitId}{device.shared ? ' · 只读' : ''}</span>
    </div>
    <div className="meta">
      <span><code>{device.serialNumber}</code></span>
      <span>{device.manufacturer} {device.model}</span>
      <span>{device.type}</span>
    </div>
    {device.shared && <p className="warning">
      这是共享设备：所有学生都能连，但只能读。需要写入请找老师换成自己的设备。
    </p>}
    <PointTable device={device} />
  </article>;
}

/** 连接指南：地址、站号与可复制的客户端代码。 */
function GuidePanel({ guide }: { guide: ConnectionGuide }) {
  return <div className="panel">
    <h2>连接指南</h2>
    <div className="endpoint">
      <span className="muted">Modbus TCP 服务器</span>
      <code>{guide.host}:{guide.port}</code>
    </div>
    <table className="tags">
      <thead><tr><th>站号</th><th>设备</th><th>读写</th></tr></thead>
      <tbody>
        {guide.groups.map(group => <tr key={group.unitId}>
          <td className="mono">{group.unitId}</td>
          <td>{group.devices.map(device => device.serialNumber).join('、') || '—'}</td>
          <td>{group.writable ? '可写' : '只读'}</td>
        </tr>)}
      </tbody>
    </table>
    <details className="guide">
      <summary>C# 客户端示例</summary>
      <pre><code>{guide.cSharp}</code></pre>
    </details>
    <details className="guide">
      <summary>Python 客户端示例</summary>
      <pre><code>{guide.python}</code></pre>
    </details>
  </div>;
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

  return <section>
    <div className="sectionTitle">
      <h1>我的设备</h1>
      <button className="plain" onClick={() => { devices.reload(); runs.reload(); }}>刷新</button>
    </div>
    <p className="muted">
      分给你的设备占站号 1，可以读写；共享设备占站号 248，所有人只能读。
      下面的地址与点表就是接线时要填的，照着填不会错。
    </p>

    {!devices.data ? <Loading {...devices} /> : list.length === 0
      ? <p className="empty">现在没有分给你的设备。找老师要几台，或者去共享池里挑。</p>
      : <div className="stack">
        {personal.length > 0 && <>
          <h2 className="groupTitle">我的设备</h2>
          {personal.map(device => <DeviceCard key={device.instanceId} device={device} />)}
        </>}
        {shared.length > 0 && <>
          <h2 className="groupTitle">共享设备</h2>
          {shared.map(device => <DeviceCard key={device.instanceId} device={device} />)}
        </>}
      </div>}

    <div className="panel" style={{ marginTop: 24 }}>
      <div className="sectionTitle">
        <h2>连接指南</h2>
      </div>
      <div className="row">
        <select value={runId} onChange={event => {
          setRunId(event.target.value);
          void action.run(() => loadGuide(event.target.value));
        }}>
          <option value="">选择一个实验实例…</option>
          {(runs.data ?? []).map(run =>
            <option key={run.id} value={run.id}>{run.name}（{run.state}）</option>)}
        </select>
      </div>
      {action.error && <p role="alert">{action.error}</p>}
      {guide && <GuidePanel guide={guide} />}
      {!guide && <p className="muted">选了实例之后，这里会给出连接地址、站号和可以直接照抄的客户端代码。</p>}
    </div>
  </section>;
}
