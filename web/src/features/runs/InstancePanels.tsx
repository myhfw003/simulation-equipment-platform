import { useAuth } from '../../app/auth';
import { useLoad } from '../../components/common/feedback';
import { Badge, Panel } from '../../components/common/ui';
import type { Api, Fault } from '../../lib/api';

/**
 * 设备档案：实例里有哪些设备，各是什么型号、什么序列号。
 *
 * 教师巡视时要知道每个点位背后是哪台设备——不然看到异常读数也不知道该查谁。
 */
export function DevicesPanel({ api, runId }: { api: Api; runId: string }) {
  const devices = useLoad(() => api.runDevices(runId));

  if (!devices.data) {
    return <Panel title="设备档案">
      <p className="muted">{devices.error ?? '正在加载…'}</p>
    </Panel>;
  }

  if (!devices.data.length) {
    return <Panel title="设备档案">
      <p className="muted">这个实例里没有设备。</p>
    </Panel>;
  }

  return <Panel title="设备档案" tools={<Badge tone="muted">{devices.data.length} 台</Badge>}>
    <div className="table-wrap">
      <table className="data">
        <thead><tr>
          <th>组件 Id</th><th>设备</th><th>序列号</th><th>厂商</th><th>型号</th>
        </tr></thead>
        <tbody>
          {devices.data.map(device => <tr key={device.componentId}>
            <td className="mono">{device.componentId}</td>
            <td>{device.displayName}</td>
            <td className="mono">{device.serialNumber}</td>
            <td className="muted">{device.manufacturer || '—'}</td>
            <td className="muted">{device.model || '—'}</td>
          </tr>)}
        </tbody>
      </table>
    </div>
  </Panel>;
}

/** 故障种类的中文名。 */
const FAULT_LABEL: Record<string, string> = {
  offline: '断线', stuck: '卡滞', drift: '漂移', noise: '噪声',
};

/**
 * 故障规则：注入过的与场景声明的故障。
 *
 * 只给教师与管理员。学生看不到真值——教师什么时候动了手脚，
 * 学生得自己从现象里判断出来。
 */
export function FaultsPanel({ api, runId }: { api: Api; runId: string }) {
  const { user } = useAuth();
  const faults = useLoad(() => api.runFaults(runId));

  if (user?.role === 'Student') {
    return <Panel title="故障规则">
      <p className="muted">
        故障真值只对教师与管理员可见。你看到的是现象：质量戳变了、读数不更新了、
        趋势不对——从现象反推是哪台设备出了问题，正是要练的能力。
      </p>
    </Panel>;
  }

  if (!faults.data) {
    return <Panel title="故障规则">
      <p className="muted">{faults.error ?? '正在加载…'}</p>
    </Panel>;
  }

  if (!faults.data.length) {
    return <Panel title="故障规则">
      <p className="muted">这个实例上没有故障规则。</p>
    </Panel>;
  }

  return <Panel title="故障规则" tools={<Badge tone="muted">{faults.data.length} 条</Badge>}>
    <div className="table-wrap">
      <table className="data">
        <thead><tr>
          <th>组件 · 点位</th><th>种类</th><th>时间窗</th><th>幅值</th>
        </tr></thead>
        <tbody>
          {faults.data.map((fault: Fault, index: number) => <tr key={index}>
            <td className="mono">{fault.componentId}.{fault.tagName}</td>
            <td><Badge tone="bad">{FAULT_LABEL[fault.kind] ?? fault.kind}</Badge></td>
            <td className="mono">
              {fault.startSeconds.toFixed(1)} – {fault.endSeconds >= 1e12 ? '∞' : fault.endSeconds.toFixed(1)} s
            </td>
            <td className="mono">{fault.magnitude}</td>
          </tr>)}
        </tbody>
      </table>
    </div>
  </Panel>;
}
