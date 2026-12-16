import type { ConnectionGuide, GuideGroup } from '../../lib/api';

/** 一行说明有哪些站号：自己的可写，共享的只读。 */
export function GuideStations({ groups }: { groups: GuideGroup[] }) {
  if (!groups.length) return <p className="muted">这个实例还没有分配设备组。</p>;
  return <p className="meta">
    {groups.map(group =>
      <span key={group.unitId}>站号 {group.unitId}（{group.writable ? '可写' : '只读'}）</span>)}
  </p>;
}

/**
 * 连接指南：地址、站号、设备清单与可直接照抄的客户端代码。
 *
 * 「我的设备」页和运行实例页共用这一块，学生在哪一页打开都能看到同一份。
 */
export function GuidePanel({ guide }: { guide: ConnectionGuide }) {
  return <div className="panel">
    <h2>连接指南</h2>
    <div className="endpoint">
      <span className="muted">Modbus TCP 服务器</span>
      <code>{guide.host}:{guide.port}</code>
    </div>
    <GuideStations groups={guide.groups} />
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
