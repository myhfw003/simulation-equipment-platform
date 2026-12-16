import { useNavigate, useParams } from 'react-router';
import { useAuth } from '../../app/auth';
import { useCallback, useEffect, useState } from 'react';
import type { Api, User, Connection, Run, GuideGroup } from '../../lib/api';
import type { Selection } from '../lessons/LessonsPage';
import { HeatGuide } from '../lessons/ExperimentPanel';
import { PointSheet } from './PointSheetPanel';
import { GuidePanel, GuideStations } from '../devices/GuidePanel';
import { Loading, Version, useAction, useLoad } from '../../components/common/feedback';
import { RunConsole } from './RunConsole';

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

type Props = { api: Api; user: User; selection: Selection; back: () => void };

export function WiringDesk({ api, user, selection, back }: Props) {
  const { lesson, runId } = selection;
  const load = useCallback(async () => {
    const [run, sheet] = await Promise.all([api.detail(runId), api.wiring(runId)]);
    if (run.ownerId !== user.userName || run.id !== runId || sheet.runId !== runId ||
        sheet.lessonId !== lesson.id || sheet.snapshotHash !== lesson.snapshotHash) {
      throw new Error('接线单与当前实验不匹配，请返回列表重新打开。');
    }
    // 接线单要展示地址与主题，但不需要凭据：用不含凭据的端点接口，
    // 口令只在本人点「查看凭据」时单独取。
    const { host, port, unitId, mqttHost, mqttPort, mqttTopicPrefix } = await api.endpoints(runId);
    return { run, sheet, host, port, unitId, mqttHost, mqttPort, mqttTopicPrefix };
  }, [api, lesson, runId, user.userName]);
  const desk = useLoad(load);
  const action = useAction();
  const [confirm, setConfirm] = useState(false);
  const data = desk.data;
  const heat = lesson.experimentKind === 'heat';
  // 连接指南单独取：它只对归属者开放，取不到也不该把整张接线单拖垮。
  const guide = useLoad(() => api.guide(runId));

  function toggle() {
    if (!data) return;
    void action.run(async () => {
      await api.toggle(runId, !data.run.modbusActivated);
      // 激活可能重新分配端口，必须读取最终的端口与绑定 IP。
      // 升温示例首次激活才启动仿真钟；同步刷新 HeatGuide，不能以领取时间推算进度。
      desk.reload();
    });
  }

  return <>
    <div className="sectionTitle">
      <button className="plain" onClick={back} disabled={action.pending}>← 我的实验</button>
      <div className="buttons">
        <button onClick={desk.reload} disabled={action.pending}>刷新接线单</button>
        {!confirm && <button className="danger" disabled={action.pending} onClick={() => setConfirm(true)}>停止实例</button>}
      </div>
    </div>
    {confirm && <div className="warning" role="group" aria-label="确认停止">
      <p>停止后当前连接将断开，仿真进度不保留。{heat && '已有上报记录仍可回看。'}你可以重新领取实验。</p>
      <div className="buttons">
        <button autoFocus disabled={action.pending} onClick={() => setConfirm(false)}>取消</button>
        <button className="danger" disabled={action.pending} onClick={() => action.run(async () => {
          await api.stop(runId);
          back();
        })}>确认停止</button>
      </div>
    </div>}
    <div className="intro">
      <h1>{lesson.title}</h1>
      <div className="meta"><Version hash={lesson.snapshotHash} /><code>实例 {runId}</code></div>
      {lesson.instructions && <p className="instructions">{lesson.instructions}</p>}
    </div>
    {action.error && <p role="alert">{action.error}</p>}
    {!data ? <Loading {...desk} /> : <>
      {heat && <HeatGuide api={api} lesson={lesson} user={user} runId={runId} />}
      <RunAccess api={api} runId={runId} data={data} heat={heat}
        pending={action.pending} confirm={confirm} onToggle={toggle}
        stations={guide.data?.groups} />
      <PointSheet api={api} sheet={data.sheet} heat={heat} />
      {guide.data && <GuidePanel guide={guide.data} />}
    </>}
  </>;
}

/**
 * 自由练习实例的接线页：没有课次，也没有冻结的点表版本，
 * 但归属者同样要拿到端点、凭据与点表，才能用自己的程序采集。
 */
export function PracticeDesk({ api, runId, back }: { api: Api; runId: string; back: () => void }) {
  const action = useAction();
  const desk = useLoad(async () => {
    const [run, sheet] = await Promise.all([api.detail(runId), api.wiring(runId)]);
    // 端点与凭据不需要课次：与课次接线单取的是同一套接口。
    const { host, port, unitId, mqttHost, mqttPort, mqttTopicPrefix } = await api.endpoints(runId);
    return { run, sheet, host, port, unitId, mqttHost, mqttPort, mqttTopicPrefix };
  });
  const [confirm, setConfirm] = useState(false);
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
        <button onClick={desk.reload} disabled={action.pending}>刷新点表</button>
        {!confirm && <button className="danger" disabled={action.pending} onClick={() => setConfirm(true)}>停止实例</button>}
      </div>
    </div>
    {confirm && <div className="warning" role="group" aria-label="确认停止">
      <p>停止后当前连接将断开，仿真进度不保留。自由练习没有课次可重领。</p>
      <div className="buttons">
        <button autoFocus disabled={action.pending} onClick={() => setConfirm(false)}>取消</button>
        <button className="danger" disabled={action.pending} onClick={() => action.run(async () => {
          await api.stop(runId);
          back();
        })}>确认停止</button>
      </div>
    </div>}
    <div className="intro">
      <h1>自由练习</h1>
      <div className="meta"><code>实例 {runId}</code></div>
      <p className="instructions">
        这个实例不属于任何课次，点表随本次实例的配置而定，没有冻结版本。
        下面是与课次接线单同一份映射：程序按它接线即可。
      </p>
    </div>
    {action.error && <p role="alert">{action.error}</p>}
    {!data ? <Loading {...desk} /> : <>
      <RunAccess api={api} runId={runId} data={data} heat={false}
        pending={action.pending} confirm={confirm} onToggle={toggle}
        stations={guide.data?.groups} />
      <PointSheet api={api} sheet={data.sheet} heat={false} />
      {guide.data && <GuidePanel guide={guide.data} />}
    </>}
  </>;
}

/**
 * 实例路由：从 URL 取实例号，找到它所属的课次再打开接线单。
 * 接线单与连接凭据只对归属者开放；教师巡视只看控制台，不进接线单。
 */
export function RunRoute() {
  const { api, user } = useAuth();
  const { runId = '' } = useParams();
  const navigate = useNavigate();
  const lessons = useLoad(api.lessons);
  const detail = useLoad(() => api.detail(runId));

  if (!user) return null;
  if (!lessons.data) return <Loading {...lessons} />;
  if (!detail.data) return <Loading {...detail} />;

  const owned = detail.data.ownerId === user.userName;
  const lesson = lessons.data.find(item => item.runId === runId);

  // 课次实例给接线单与点表；自由练习的实例只有控制台。
  // 巡视别人的实例只给控制台：点位可看、故障可注入，别的都不给。
  return <>
    <RunConsole api={api} runId={runId} />
    {owned
      ? (lesson
        ? <WiringDesk api={api} user={user} selection={{ lesson, runId }} back={() => navigate('/lessons')} />
        : <PracticeDesk api={api} runId={runId} back={() => navigate('/runs')} />)
      : <div className="panel">
        <h2>巡视视图</h2>
        <p className="muted">
          这是 {detail.data.ownerId} 的实例。可以看点位、注入故障；
          接线单、连接凭据、时钟与写入仍只对归属者开放。
        </p>
      </div>}
  </>;
}
