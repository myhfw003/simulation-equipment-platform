import { useNavigate, useParams } from 'react-router';
import { useAuth } from '../../app/auth';
import { useEffect, useState } from 'react';
import type { Api, Connection, Run, GuideGroup } from '../../lib/api';
import { PointSheet } from './PointSheetPanel';
import { GuidePanel, GuideStations } from '../devices/GuidePanel';
import { SharePanel } from '../scenes/SharePanel';
import { AccessPanel } from './AccessPanel';
import { Loading, useAction, useLoad } from '../../components/common/feedback';
import { Tabs } from '../../components/common/ui';
import { RunConsole } from './RunConsole';
import { DevicesPanel, FaultsPanel } from './InstancePanels';

function Endpoint({ host, port }: { host: string; port: number }) {
  const [status, setStatus] = useState('');
  const address = host + ':' + port;
  async function copy() {
    try {
      await navigator.clipboard.writeText(address);
      setStatus('地址已复制');
    } catch {
      setStatus('浏览器不支持自动复制，请选中地址手动复制。');
    }
  }
  return <div>
    <div className="endpoint"><code>{address}</code>
      <button type="button" className="plain" onClick={copy}>复制地址</button>
    </div>
    {status && <small role="status">{status}</small>}
  </div>;
}

function Credentials({ api, id }: { api: Api; id: string }) {
  const [secret, setSecret] = useState<Pick<Connection, 'mqttUserName' | 'mqttPassword'>>();
  const action = useAction();
  useEffect(() => {
    if (!secret) return;
    const hide = () => setSecret(undefined);
    const timer = window.setTimeout(hide, 30000);
    document.addEventListener('visibilitychange', hide);
    window.addEventListener('pagehide', hide);
    return () => {
      window.clearTimeout(timer);
      document.removeEventListener('visibilitychange', hide);
      window.removeEventListener('pagehide', hide);
    };
  }, [secret]);

  function reveal() {
    if (secret) return setSecret(undefined);
    void action.run(async () => {
      const { mqttUserName, mqttPassword } = await api.connection(id);
      if (!mqttUserName || !mqttPassword) throw new Error('此实例没有可用的 MQTT 凭据。');
      if (!document.hidden) setSecret({ mqttUserName, mqttPassword });
    });
  }

  return <>
    <button disabled={action.pending} onClick={reveal} aria-expanded={!!secret}>
      {secret ? '隐藏凭据' : action.pending ? '正在获取…' : '查看凭据'}
    </button>
    {secret && <div className="secret">
      <small>仅本人使用，30 秒后自动隐藏</small>
      <div>用户名 <code>{secret.mqttUserName}</code></div>
      <div>密码 <code>{secret.mqttPassword}</code></div>
    </div>}
    {action.error && <p role="alert">{action.error}</p>}
  </>;
}

/** 连接端点、激活与凭据。课次接线单与自由练习点表共用这一块。 */
function RunAccess({ api, runId, data, heat, pending, confirm, onToggle, stations }: {
  api: Api;
  runId: string;
  data: {
    run: Run;
    host: string; port: number; unitId: number;
    mqttHost: string; mqttPort: number; mqttTopicPrefix: string;
  };
  heat: boolean;
  pending: boolean;
  confirm: boolean;
  onToggle: () => void;
  /** 设备组分到的站号。一个实例可能同时有可写的个人站号和只读的共享站号。 */
  stations?: GuideGroup[];
}) {
  return <div className="protocols">
    <section className="panel">
      <div className="row"><h2>Modbus TCP</h2>
        <span className={'state' + (data.run.modbusActivated ? ' on' : '')}>
          {data.run.modbusActivated ? '已激活' : '待激活'}
        </span>
      </div>
      <Endpoint host={data.host} port={data.port} />
      {stations?.length
        ? <GuideStations groups={stations} />
        : <p>站号 {data.unitId}</p>}
      <p>{data.run.modbusActivated ? '绑定 IP ' + data.run.allowedIp : '激活后请从同一台电脑连接'}</p>
      <button className={data.run.modbusActivated ? '' : 'primary'} onClick={onToggle} disabled={pending || confirm}>
        {pending ? '处理中…' : data.run.modbusActivated ? '撤销激活' : heat ? '激活实验' : '激活 Modbus'}
      </button>
    </section>
    <section className="panel">
      <h2>MQTT</h2>
      <Endpoint host={data.mqttHost} port={data.mqttPort} />
      <p>主题前缀 <code>{data.mqttTopicPrefix}</code></p>
      <Credentials api={api} id={runId} />
    </section>
  </div>;
}

/** 实例页的标签。顺序按「先看什么后看什么」排。 */
type DeskTab = 'console' | 'wiring' | 'access' | 'devices' | 'faults' | 'share';

const DESK_TABS: { key: DeskTab; label: string }[] = [
  { key: 'console', label: '控制台' },
  { key: 'wiring', label: '连接与接线' },
  { key: 'access', label: '接入方式' },
  { key: 'devices', label: '设备档案' },
  { key: 'faults', label: '故障规则' },
  { key: 'share', label: '共享成员' },
];

/**
 * 实例页：端点、凭据、点表与连接指南。
 *
 * 平台是通用的虚拟设备平台，实例不挂在课次上：谁开的谁用，
 * 打开就能拿到地址、站号、点表和可照抄的客户端代码。
 */
export function InstanceDesk({ api, runId, back }: { api: Api; runId: string; back: () => void }) {
  const action = useAction();
  const desk = useLoad(async () => {
    const [run, sheet] = await Promise.all([api.detail(runId), api.wiring(runId)]);
    // 端点与凭据用不含凭据的端点接口：口令只在本人点「查看凭据」时单独取。
    const { host, port, unitId, mqttHost, mqttPort, mqttTopicPrefix } = await api.endpoints(runId);
    return { run, sheet, host, port, unitId, mqttHost, mqttPort, mqttTopicPrefix };
  });
  const [confirm, setConfirm] = useState(false);
  const [tab, setTab] = useState<DeskTab>('console');
  const data = desk.data;
  // 连接指南单独取：取不到也不该把整张点表拖垮。
  const guide = useLoad(() => api.guide(runId));

  function toggle() {
    if (!data) return;
    void action.run(async () => {
      await api.toggle(runId, !data.run.modbusActivated);
      // 激活可能重新分配端口，端点要重新取。
      desk.reload();
    });
  }

  return <>
    <div className="sectionTitle">
      <button className="plain" onClick={back} disabled={action.pending}>← 我的实例</button>
      <div className="buttons">
        <button onClick={desk.reload} disabled={action.pending}>刷新</button>
        {!confirm && <button className="danger" disabled={action.pending} onClick={() => setConfirm(true)}>停止实例</button>}
      </div>
    </div>
    {confirm && <div className="warning" role="group" aria-label="确认停止">
      <p>停止后当前连接将断开，仿真进度不保留。</p>
      <div className="buttons">
        <button autoFocus disabled={action.pending} onClick={() => setConfirm(false)}>取消</button>
        <button className="danger" disabled={action.pending} onClick={() => action.run(async () => {
          await api.stop(runId);
          back();
        })}>确认停止</button>
      </div>
    </div>}
    <div className="intro">
      <h1>{data?.run.name ?? '实例'}</h1>
      <div className="meta"><code>实例 {runId}</code></div>
    </div>
    {action.error && <p role="alert">{action.error}</p>}
    {!data ? <Loading {...desk} /> : <>
      <Tabs tabs={DESK_TABS} active={tab} onChange={setTab} />
      <div className="tab-body">
        {tab === 'console' && <RunConsole api={api} runId={runId} />}
        {tab === 'wiring' && <>
          <RunAccess api={api} runId={runId} data={data} heat={false}
            pending={action.pending} confirm={confirm} onToggle={toggle}
            stations={guide.data?.groups} />
          <PointSheet api={api} sheet={data.sheet} heat={false} />
          {guide.data && <GuidePanel guide={guide.data} />}
        </>}
        {tab === 'access' && <AccessPanel api={api} runId={runId} />}
        {tab === 'devices' && <DevicesPanel api={api} runId={runId} />}
        {tab === 'faults' && <FaultsPanel api={api} runId={runId} />}
        {tab === 'share' && <SharePanel runId={runId} />}
      </div>
    </>}
  </>;
}

/**
 * 实例路由：从 URL 取实例号。
 * 连接凭据与点表只对归属者开放；教师巡视只看控制台。
 */
export function RunRoute() {
  const { api, user } = useAuth();
  const { runId = '' } = useParams();
  const navigate = useNavigate();
  const detail = useLoad(() => api.detail(runId));

  if (!user) return null;
  if (!detail.data) return <Loading {...detail} />;

  // 归属者或共享实例的参与者都按「自己人」处理：能拿凭据、点表、写入与时钟。
  const owned = detail.data.ownerId === user.userName || detail.data.canOperate === true;

  // 归属者拿到端点、凭据与点表；巡视别人的实例只给控制台：
  // 点位可看、故障可注入，别的都不给。
  return <>
    {owned
      ? <InstanceDesk api={api} runId={runId} back={() => navigate('/runs')} />
      : <>
        <RunConsole api={api} runId={runId} />
        <div className="panel">
          <h2>巡视视图</h2>
          <p className="muted">
            这是 {detail.data.ownerId} 的实例。可以看点位、注入故障；
            连接凭据、时钟与写入仍只对归属者开放。
          </p>
        </div>
      </>}
  </>;
}
