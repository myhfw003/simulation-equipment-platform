import { useState } from 'react';
import { useAction, useLoad } from '../../components/common/feedback';
import { Switch } from '../../components/common/ui';
import type { Api, RunAccess } from '../../lib/api';

/**
 * 接入面板：同网段放行与连接令牌。
 *
 * 两条并行的通道：
 * 同网段放行——受信任网段里的机器直接连 Modbus，不用任何凭证；
 * 连接令牌——出示一次，服务端把这台机器的来源地址记进准入名单，
 * 之后就能用标准 Modbus 工具照常连。
 *
 * 令牌只显示一次：服务端只留哈希，丢了只能重新签发。
 */
export function AccessPanel({ api, runId }: { api: Api; runId: string }) {
  const loaded = useLoad(() => api.access(runId));
  const action = useAction();
  // 接口回来的状态与「用户刚点的那一下」分开存：点下去立刻翻，
  // 服务端认完再由接口结果说了算。失败时回落成服务端的值。
  const [access, setAccess] = useState<RunAccess>();
  const [optimistic, setOptimistic] = useState<boolean>();
  const [writeOptimistic, setWriteOptimistic] = useState<boolean>();
  const [token, setToken] = useState('');

  const data = access ?? loaded.data;
  const sameSubnet = optimistic ?? data?.sameSubnetAllowed ?? false;
  // 写开关默认开着：学生程序要能控执行器。只读工位是教师演示时手动切过去的。
  const writeEnabled = writeOptimistic ?? data?.writeEnabled ?? true;

  async function toggleSameSubnet(enabled: boolean) {
    setOptimistic(enabled);
    try {
      setAccess(await api.setSameSubnet(runId, enabled));
    } finally {
      setOptimistic(undefined);
    }
  }

  async function toggleWrite(enabled: boolean) {
    setWriteOptimistic(enabled);
    try {
      setAccess(await api.setWriteEnabled(runId, enabled));
    } finally {
      setWriteOptimistic(undefined);
    }
  }

  async function issue() {
    const result = await api.issueConnectionToken(runId);
    setToken(result.token);
    setAccess(await api.access(runId));
  }

  async function revoke() {
    await api.revokeConnectionToken(runId);
    setToken('');
    setAccess(await api.access(runId));
  }

  if (!data) return null;

  return <div className="panel">
    <h2>接入方式</h2>
    <p className="muted">
      两条通道并行：同网段的机器直接连；不在同网段的，出示一次连接令牌，
      服务端把这台机器的来源地址记进准入名单，之后照常用 Modbus 工具连。
    </p>
    <div className="row">
      <Switch checked={writeEnabled} disabled={action.pending}
        onChange={enabled => void action.run(() => toggleWrite(enabled))}>
        允许写入
      </Switch>
      <small className="muted">
        关掉后这个实例是只读工位：Modbus 拒写、MQTT 命令主题拒发。适合多组学生同看一份设备。
      </small>
    </div>
    <div className="row">
      <label className="inline">
        <input type="checkbox" checked={sameSubnet} disabled={action.pending}
          onChange={event => void action.run(() => toggleSameSubnet(event.target.checked))} />
        同网段放行
      </label>
      <small className="muted">开启后 Modbus 端口对这些网段直接开放</small>
    </div>
    <p className="muted">
      {data.trustedCidrs.length
        ? '受信任网段：' + data.trustedCidrs.join('、')
        : '本部署没有配置受信任网段，同网段放行暂时不起作用。'}
    </p>
    <div className="buttons">
      <button disabled={action.pending} onClick={() => void action.run(issue)}>
        {action.pending ? '处理中…' : data.hasConnectionToken ? '重新签发令牌' : '签发连接令牌'}
      </button>
      {data.hasConnectionToken &&
        <button disabled={action.pending} onClick={() => void action.run(revoke)}>作废令牌</button>}
    </div>
    {data.hasConnectionToken && !token &&
      <p className="muted">
        令牌已于 {new Date(data.connectionTokenCreatedAt!).toLocaleString('zh-CN')} 签发。
        重新签发会让旧令牌失效。
      </p>}
    {token && <div className="secret">
      <small>连接令牌：交给要连这台设备的人</small>
      <div><code>{token}</code></div>
      <small>只显示这一次。对方在将来运行 Modbus 程序的那台机器上打开「接入设备」页面填它。</small>
    </div>}
    {action.error && <p role="alert">{action.error}</p>}
  </div>;
}
