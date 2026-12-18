import type { ConnectionGuide, GuideGroup } from '../../lib/api';

/** 一行说明有哪些站号：自己的可写，共享的只读。 */
export function GuideStations({ groups }: { groups: GuideGroup[] }) {
  if (!groups.length) return <p className="sub">这个实例还没有分配设备组。</p>;
  return <div className="chips">
    {groups.map(group =>
      <span key={group.unitId} className={'badge ' + (group.writable ? 'ok' : 'muted')}>
        站号 {group.unitId} · {group.writable ? '可写' : '只读'}
      </span>)}
  </div>;
}

/**
 * 连接指南：地址、站号、设备清单与可直接照抄的客户端代码。
 *
 * 「我的设备」页和运行实例页共用这一块，学生在哪一页打开都能看到同一份。
 */
export function GuidePanel({ guide }: { guide: ConnectionGuide }) {
  return <section className="panel">
    <div className="panel-head"><h3 className="panel-title">连接指南</h3></div>
    <div className="panel-body">
      <div className="creds">
        <div className="cred">
          <div className="cred-k"><span>Modbus TCP 服务器</span><em>按点表寻址</em></div>
          <div className="cred-v"><span className="secret">{guide.host}:{guide.port}</span></div>
        </div>
        {guide.groups.map(group => <div className="cred" key={group.unitId}>
          <div className="cred-k">
            <span>站号 {group.unitId}</span>
            <em>{group.writable ? '可写' : '只读'}</em>
          </div>
          <div className="cred-v">
            <span className="sub">
              {group.devices.map(device => device.serialNumber).join('、') || '—'}
            </span>
          </div>
        </div>)}
      </div>

      <div className="table-wrap">
        <table className="data">
          <thead><tr><th>站号</th><th>设备</th><th>读写</th></tr></thead>
          <tbody>
            {guide.groups.map(group => <tr key={group.unitId}>
              <td className="mono">{group.unitId}</td>
              <td>{group.devices.map(device => device.serialNumber).join('、') || '—'}</td>
              <td>{group.writable ? '可写' : '只读'}</td>
            </tr>)}
          </tbody>
        </table>
      </div>

      <div className="od-stack" style={{ '--od-gap': '14px', marginTop: 14 } as React.CSSProperties}>
        <div>
          <div className="code-head"><span className="label">Python 客户端示例</span></div>
          <pre className="code"><code>{guide.python}</code></pre>
        </div>
        <div>
          <div className="code-head"><span className="label">C# 客户端示例</span></div>
          <pre className="code"><code>{guide.cSharp}</code></pre>
        </div>
      </div>
    </div>
  </section>;
}
