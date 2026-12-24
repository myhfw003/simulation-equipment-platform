export type User = { userName: string; displayName: string; role: 'Admin' | 'Teacher' | 'Student' };
/** 开发环境的演示账号（Demo:Enabled=true 时出现）。 */
export type DemoAccount = { userName: string; displayName: string; role: 'Admin' | 'Teacher' | 'Student'; password: string };
export type Template = {
  id: number; name: string; ownerId: string;
  schemaVersion: number; isPublic: boolean; updatedAt: string;
};

/** 模板里的一个组件。参数值都是数值，枚举参数按下标传入。 */
export type TemplateComponent = { id: string; type: string; parameters: Record<string, number> };
/** 组件之间的一条连线，格式「组件Id.端口名」。 */
export type TemplateConnection = { from: string; to: string };
/** 点位与 Modbus 寄存器的绑定。 */
export type TemplateBinding = {
  component: string; tag: string; area: string; address: number; order: string; base: number;
};
/** 声明式故障。 */
export type TemplateFault = {
  component: string; tag: string; kind: string;
  startSeconds: number; endSeconds: number | null; magnitude: number; seed: number;
};
export type Outdoor = {
  mode: string; temperature: number; light: number; humidity: number; co2: number;
  meanTemperature: number; temperatureAmplitude: number; peakLight: number;
};
/** 场景模板的完整内容。与后端 SceneTemplate 一一对应。 */
export type SceneTemplate = {
  schemaVersion: number; name: string; stepSeconds: number; startTime: string;
  outdoor: Outdoor;
  components: TemplateComponent[];
  connections: TemplateConnection[];
  bindings: TemplateBinding[];
  faults: TemplateFault[];
};
export type AdminUser = {
  userName: string; displayName: string; role: 'Admin' | 'Teacher' | 'Student';
  isActive: boolean; createdAt: string; source: string;
  // 管理员单独设定的实例上限；null 表示沿用全局默认，0 表示不限。
  runQuota?: number | null;
};
export type ImportResult = { created: number; skipped: number; failed: number };
export type AuditEntry = {
  occurredAt: string; userId: string; action: string;
  targetType: string; targetId: string; detail: string; ipAddress: string;
};
export type AuditPage = { items: AuditEntry[]; total: number; limit: number; offset: number };

export type Run = {
  id: string; ownerId: string; name: string; state: string; createdAt: string;
  componentCount: number; stepSeconds: number; simTime: string;
  modbusActivated: boolean; allowedIp: string | null;
  // 查看者能不能像归属者一样操作：归属者或共享实例的参与者。
  canOperate?: boolean;
  // 实例所属节点号（多节点部署时 >0；单节点为 0）。
  nodeId?: number;
};
export type RunPage = { items: Run[]; total: number; skip: number; take: number };
export type ClusterPeer = { nodeId: number; url: string };
export type NodeInfo = {
  nodeId: number; publicUrl: string; modbusPublicHost: string; mqttPublicHost: string;
  publishedInstances: number; maxTotalRuns: number; modbusPortCount: number; modbusCapacity: number;
  modbusReserved: number; peers?: ClusterPeer[];
};
export type BatchActivateItem = { runId: string; ok: boolean; port: number | null; unitId: number | null; error: string | null };
export type BatchStopItem = { runId: string; ok: boolean; error: string | null };
export type Endpoints = {
  host: string; port: number; unitId: number; mqttHost: string; mqttPort: number;
  mqttTopicPrefix: string;
};
export type Connection = {
  host: string; port: number; unitId: number; mqttHost: string; mqttPort: number;
  mqttUserName: string | null; mqttPassword: string | null; mqttTopicPrefix: string;
};
type Binding = {
  area: 'Coil' | 'DiscreteInput' | 'InputRegister' | 'HoldingRegister';
  displayAddress: number; addressBase: number; offset: number; scale: number; valueOffset: number;
  wordCount: number; byteOrder: string; unitId: number; writable: boolean;
};
type Topic = { deviceId: string; telemetryTopic: string; commandTopic: string | null; field: string };
export type Point = {
  deviceId: string; pointId: string; tagName: string; displayName: string; unit: string;
  dataType: string; access: 'Read' | 'Write' | 'ReadWrite'; modbus: Binding[]; mqtt: Topic[];
};
export type Clock = {
  runId: string; state: string; speed: number; paused: boolean;
  elapsedSeconds: number; stepSeconds: number; simTime: string;
};
export type Component = { id: string; type: string; displayName: string };
export type SnapshotTag = {
  componentId: string; tagName: string; displayName: string; unit: string; access: string;
  semantic: 'Measurement' | 'Setpoint' | 'Status' | 'Quality';
  value: number; quality: string; min: number; max: number; timestamp: string;
};
export type Snapshot = {
  runId: string; state: string; speed: number; paused: boolean; elapsedSeconds: number;
  simTime: string; stepSeconds: number; components: Component[]; tags: SnapshotTag[];
};

export type Wiring = {
  schemaVersion: number; runId: string; lessonId: number | null; snapshotHash: string | null;
  rows: Point[];
};

/** 协议调试：Modbus 读取预览里解码出来的一行。 */
export type ModbusPreviewValue = {
  componentId: string; tagName: string; displayAddress: number; dataType: string; unit: string;
  rawValue: number; value: number; wordCount: number; byteOrder: string;
};
/** 协议调试：预览一帧 Modbus 读取的结果。 */
export type ModbusPreview = {
  ok: boolean; error: string | null; functionCode: number; unitId: number;
  startAddress: number; quantity: number; tx: string; rx: string;
  words: number[]; values: ModbusPreviewValue[];
};
/** 历史一帧：某个仿真整秒时刻的点位值与质量，键为「组件.点位」。 */
export type HistoryFrame = {
  t: number; simTime: string; values: Record<string, number>; qualities: Record<string, string>;
};
/** 实例的点位历史：每仿真秒一帧，内存保留最近一段（刷新或重启后不保留）。 */
export type RunHistory = {
  runId: string; state: string; capacitySeconds: number; stepSeconds: number; frames: HistoryFrame[];
};
/** 协议调试：一台设备的 MQTT 主题与当前遥测载荷样例。 */
export type MqttSample = {
  componentId: string; groupId: number; writable: boolean;
  telemetryTopic: string; commandTopic: string | null; statusTopic: string; payload: string;
};

// 设备类型元数据：由后端提供，前端不硬编码设备清单。
export type DevicePort = { name: string; direction: 'In' | 'Out'; kind: string };
export type DeviceTag = {
  name: string; displayName: string;
  semantic: 'Measurement' | 'Setpoint' | 'Status' | 'Quality';
  access: string; dataType: string; unit: string;
  min: number; max: number; scale: number; offset: number;
};
export type DeviceParameter = {
  name: string; displayName: string; kind: 'number' | 'enum';
  unit: string;
  // 默认值按类型分开：数值看 defaultNumber，枚举与文本看 defaultText。
  // 枚举的默认值是选项本身，不是选项下标。
  defaultNumber: number | null; defaultText: string | null;
  // 量程上下限为 null 表示不限。
  min: number | null; max: number | null;
  options: string[]; description: string;
};
export type DeviceType = {
  type: string; displayName: string; category: string;
  // 设备档案：厂商与型号。空表示通用型设备。
  manufacturer: string; model: string;
  // 短名：场景展开时用它派生组件 Id（th、th2、th3）。
  shortName: string;
  ports: DevicePort[]; tags: DeviceTag[]; parameters: DeviceParameter[];
  // 校准入口：逐点位给出，设备库据此派生每台设备的个体偏差。
  calibrations: {
    pointName: string; parameterName: string; unit: string;
    stdDev: number; limit: number;
  }[];
  // 接线端子：接到哪种组件的哪个端口。
  wires: { peerType: string; peerPort: string; devicePort: string }[];
};


/** 库存里的一台设备。 */
export type DeviceInstance = {
  id: number; type: string; displayName: string; serialNumber: string;
  manufacturer: string; model: string; state: string; ownerId: string;
  seed: number; calibration: Record<string, number>; createdAt: string;
};
/** 设备库分页结果。 */
export type DevicePage = { items: DeviceInstance[]; total: number };
/** 批量创建里的一项：类型 × 数量。 */
export type DeviceBatchItem = { type: string; count: number; parameters?: Record<string, number> };
/** 一条设备指派。 */
/** 学生名单里的一项。 */
export type DeviceStudent = { userName: string; displayName: string };
/** 场景里的一种设备。 */
export type SceneDeviceItem = {
  type: string; count: number; parameters?: Record<string, number>;
  // 来源：Generated 现场生成，Stock 取自设备库存并继承其个体特征。
  source?: string;
  // 逐台参数覆盖：下标对应组内第几台（从 0 起）。null 表示这一台不覆盖。
  perDevice?: (Record<string, number> | null)[];
  // 逐台显示名：下标对应组内第几台（从 0 起）。
  displayNames?: (string | null)[];
};
/** 场景的室外条件。 */
export type SceneOutdoor = {
  mode: string; temperature: number; light: number; humidity: number; co2: number;
};
/** 剧本故障：引用「第几组第几台」的哪个点位。 */
export type SceneFault = {
  groupIndex: number; deviceIndex: number; tagName: string; kind: string;
  startSeconds: number; endSeconds: number | null; magnitude: number; note: string | null;
};
/** 场景：过程底座加若干种设备，各有不同数量。 */
export type Scene = {
  id: number; name: string; description: string; ownerId: string; isPublic: boolean;
  processType: string; processParameters: Record<string, number>;
  devices: SceneDeviceItem[]; startTime: string; stepSeconds: number;
  createdAt: string; updatedAt: string;
  outdoor: SceneOutdoor; faults: SceneFault[];
};
/** 场景实例里的一台设备。 */
export type SceneInstanceDevice = { serialNumber: string; type: string; displayName: string };
/** 共享实例的参与者。 */
export type SceneParticipant = { userName: string; displayName: string };
/** 生成邀请码的结果。邀请码明文只给这一次。 */
export type SceneInvite = { instanceId: number; code: string; participantCount: number };
/** 展开明细里的一台设备占的地址段。 */
export type SceneAddressSegment = { area: string; displayAddress: number; wordCount: number };
/** 展开明细里的一台设备：展开那一刻的快照。 */
export type SceneInstanceDeviceDetail = {
  serialNumber: string; type: string; displayName: string; componentId: string;
  manufacturer: string; model: string; unitId: number;
  addressSegments: SceneAddressSegment[];
  calibration: Record<string, number>; parameters: Record<string, number>;
};
/** 一次展开的场景实例。 */
export type SceneInstance = {
  id: number; sceneId: number; name: string; ownerId: string; mode: string;
  runId: string; devices: SceneInstanceDevice[];
  participants: SceneParticipant[];
  running: boolean; createdAt: string;
  // 展开明细：设备实例与地址段。没保留时为空。
  detail: SceneInstanceDeviceDetail[];
  detailRetained: boolean;
};
/** 批量铺开的结果：一个学生分到了什么。 */
export type DeviceDistributeItem = {
  assignee: string; count: number; serialNumbers: string[];
};
/** 批量铺开的结果。unassigned 是没分到设备的学生。 */
export type DeviceDistributeResult = {
  items: DeviceDistributeItem[]; unassigned: string[];
};
export type DeviceAssignment = {
  instanceId: number; serialNumber: string; displayName: string;
  type: string; assigneeUserName: string;
};
/** 点表里的一行。 */
export type DevicePoint = {
  componentId: string; tagName: string; displayName: string; unit: string;
  dataType: string; access: string; area: string; displayAddress: number;
  wordCount: number; scale: number; offset: number;
};
/** 学生看到的一台设备。 */
export type MyDevice = {
  instanceId: number; serialNumber: string; displayName: string; type: string;
  manufacturer: string; model: string; shared: boolean; unitId: number;
  points: DevicePoint[];
};
/** 指南里的一个设备组：一个站号。 */
export type GuideGroup = {
  unitId: number; writable: boolean;
  devices: {
    serialNumber: string; displayName: string; type: string;
    manufacturer: string; model: string;
  }[];
  points: (DevicePoint & { unitId: number })[];
};
/** 连接指南：地址、站号、点表与可复制的客户端代码。 */
export type ConnectionGuide = {
  runId: string; protocol: string; host: string; port: number;
  groups: GuideGroup[];
  mqttHost: string; mqttPort: number; mqttUserName: string | null; mqttTopicPrefix: string;
  cSharp: string; python: string;
};
/** 实例的接入方式。 */
export type RunAccess = {
  runId: string; sameSubnetAllowed: boolean; hasConnectionToken: boolean;
  connectionTokenCreatedAt: string | null; trustedCidrs: string[];
  // 实例是否允许写入。关掉时是只读工位。
  writeEnabled: boolean;
};
/** 实例里的一台设备：设备档案，不是实时读数。 */
export type RunDevice = {
  componentId: string; serialNumber: string; type: string;
  displayName: string; manufacturer: string; model: string;
};
/** 过程底座的一个可调参数。 */
export type ProcessParameter = {
  name: string; displayName: string; kind: string; unit: string;
  defaultNumber: number | null; defaultText: string | null;
  min: number | null; max: number | null; options: string[]; description: string;
};
/** 过程底座的元数据。 */
export type ProcessType = {
  type: string; displayName: string; category: string; parameters: ProcessParameter[];
};
/** 签发的连接令牌。明文只显示一次。 */
export type ConnectionToken = { runId: string; token: string; createdAt: string };
/** 凭令牌换来的连接包：地址、站号、点表与示例代码。 */
export type ConnectionGrant = {
  runId: string; name: string; host: string; port: number; unitId: number;
  groups: GuideGroup[]; cSharp: string; python: string;
};

export type FaultKind = 'offline' | 'stuck' | 'drift' | 'noise';
export type Fault = {
  componentId: string; tagName: string; kind: string;
  startSeconds: number; endSeconds: number; magnitude: number; injectedAtSeconds: number;
};

async function request(path: string, method = 'GET', body?: unknown, contentType = 'application/json'): Promise<Response> {
  try {
    return await fetch('/api' + path, {
      method, credentials: 'same-origin', mode: 'same-origin', cache: 'no-store',
      redirect: 'error', signal: AbortSignal.timeout(20000),
      ...(body === undefined ? {} : {
        headers: { 'Content-Type': contentType },
        body: typeof body === 'string' ? body : JSON.stringify(body),
      }),
    });
  } catch {
    throw new Error(method === 'GET' ? '无法连接服务器，请检查网络后重试。' : '没有收到服务器确认。请先刷新查看结果，再决定是否重试。');
  }
}

async function json<T>(response: Response): Promise<T> {
  try {
    return await response.json();
  } catch {
    throw new Error('服务器返回的数据格式不正确，请检查服务地址。');
  }
}

export async function currentUser() {
  const response = await request('/me');
  if (response.status === 401) return null;
  if (!response.ok) throw new Error('无法确认登录状态，请重试。');
  return json<User>(response);
}

export async function demoAccounts(): Promise<DemoAccount[]> {
  try {
    const response = await request('/auth/demo-accounts');
    if (!response.ok) return [];
    return await json<DemoAccount[]>(response);
  } catch {
    return [];
  }
}

export async function login(userName: string, password: string) {
  const response = await request('/auth/login', 'POST', { userName, password });
  if (response.status === 401) throw new Error('用户名或密码不正确。');
  // 失败次数过多会被服务端锁定一段时间，按服务端给的秒数提示用户。
  if (response.status === 429) {
    const retryAfter = Number(response.headers.get('Retry-After') ?? '');
    throw new Error(
      Number.isFinite(retryAfter) && retryAfter > 0
        ? `登录失败次数过多，请 ${retryAfter} 秒后再试。`
        : '登录失败次数过多，请稍后再试。',
    );
  }
  if (!response.ok) throw new Error('登录失败，请稍后重试。');
  return json<User>(response);
}

/**
 * 凭连接令牌换准入。
 *
 * 不需要登录：令牌本身就是凭证。登记按来源地址生效，
 * 所以要在将来运行 Modbus 程序的那台机器上打开这个页面。
 */
export async function redeemConnectionToken(token: string) {
  const response = await request('/connections/redeem', 'POST', { token: token.trim() });
  if (response.status === 400) throw new Error('请填写连接令牌。');
  if (response.status === 404) throw new Error('连接令牌无效。');
  if (!response.ok) throw new Error('兑换失败，请确认令牌后重试。');
  return json<ConnectionGrant>(response);
}

export function createApi(expire: () => void) {
  async function send(path: string, method = 'GET', body?: unknown, contentType = 'application/json') {
    const result = await request(path, method, body, contentType);
    if (result.ok) return result;
    if (result.status === 401) {
      expire();
      throw new Error('登录已过期，请重新登录。');
    }
    if (result.status === 403) throw new Error('当前账号没有这项权限。');
    if (result.status === 404) throw new Error('请求的内容不存在或已不可用，请刷新页面后重试。');
    if (result.status === 400 || result.status === 409) {
      const data = await result.json().catch(() => null);
      const message = typeof data === 'string' ? data : data?.detail;
      if (typeof message === 'string' && message) throw new Error(message);
    }
    throw new Error('请求失败（' + result.status + '），请刷新后重试。');
  }

  const run = (id: string) => '/runs/' + encodeURIComponent(id);
  return {
    logout: () => send('/auth/logout', 'POST'),
    // 账号与审计（管理员）。
    adminUsers: () => send('/admin/users').then(json<AdminUser[]>),
    setRunQuota: (userName: string, maxRuns: number | null) =>
      send('/admin/users/' + encodeURIComponent(userName) + '/run-quota', 'POST', { maxRuns }),
    createUser: (input: { userName: string; displayName: string; password: string; role: string }) =>
      send('/admin/users', 'POST', input).then(json<AdminUser>),
    importUsers: (csv: string) =>
      send('/admin/users/import', 'POST', csv, 'text/plain; charset=utf-8').then(json<ImportResult>),
    setUserActive: (userName: string, active: boolean) =>
      send('/admin/users/' + encodeURIComponent(userName) + (active ? '/enable' : '/disable'), 'POST'),
    resetPassword: (userName: string, newPassword: string) =>
      send('/admin/users/' + encodeURIComponent(userName) + '/reset-password', 'POST', { newPassword }),
    audit: (filter: { action?: string; actor?: string; from?: string; to?: string; limit?: number; offset?: number }) => {
      const query = new URLSearchParams();
      if (filter.action) query.set('action', filter.action);
      if (filter.actor) query.set('actor', filter.actor);
      if (filter.from) query.set('from', filter.from);
      if (filter.to) query.set('to', filter.to);
      query.set('limit', String(filter.limit ?? 50));
      query.set('offset', String(filter.offset ?? 0));
      return send('/admin/audit?' + query.toString()).then(json<AuditPage>);
    },
    detail: (id: string) => send(run(id)).then(json<Run>),
    // 学生只返回自己的实例；教师与管理员返回全部，可用 owner 过滤。
    runs: (owner?: string) => send('/runs' + (owner ? '?owner=' + encodeURIComponent(owner) : '')).then(json<Run[]>),
    // 分页 + 筛选的实例列表（带 skip/take 时后端返回 {items,total,skip,take}）。
    runsPage: (query: { owner?: string; skip?: number; take?: number; status?: string } = {}) => {
      const search = new URLSearchParams();
      if (query.owner) search.set('owner', query.owner);
      search.set('skip', String(query.skip ?? 0));
      search.set('take', String(query.take ?? 50));
      if (query.status) search.set('status', query.status);
      return send('/runs?' + search.toString()).then(json<RunPage>);
    },
    batchActivate: (runIds: string[]) =>
      send('/runs/batch/activate', 'POST', { runIds }).then(json<BatchActivateItem[]>),
    batchStop: (runIds: string[]) =>
      send('/runs/batch/stop', 'POST', { runIds }).then(json<BatchStopItem[]>),
    batchConnectionCsv: (runIds: string[]) =>
      send('/runs/batch/connection-info?format=csv', 'POST', { runIds }).then(result => result.blob()),
    connection: (id: string) => send(run(id) + '/connection-info').then(json<Connection>),
    // 展示地址用这个：只取端口与地址，不把 MQTT 口令带回浏览器。
    endpoints: (id: string) => send(run(id) + '/endpoints').then(json<Endpoints>),
    toggle: (id: string, active: boolean) =>
      send(run(id) + (active ? '/activate' : '/deactivate'), 'POST')
        .then(json<{ runId: string; port: number; activated: boolean; allowedIp: string | null }>),
    stop: (id: string) => send(run(id) + '/stop', 'POST'),
    wiring: (id: string) => send(run(id) + '/wiring').then(json<Wiring>),
    // 点位历史：每仿真整秒一帧，内存保留最近 30 分钟。只读。
    history: (id: string) => send(run(id) + '/history').then(json<RunHistory>),
    historyCsv: (id: string) => send(run(id) + '/history?format=csv').then(result => result.blob()),
    // 协议调试：预览一帧读取（不改任何点位），与一台设备的 MQTT 遥测样例。
    previewModbusRead: (id: string, area: 'holding' | 'coil', startAddress: number, quantity: number) =>
      send(run(id) + '/debug/modbus-read', 'POST', { area, startAddress, quantity }).then(json<ModbusPreview>),
    mqttSample: (id: string, device: string) =>
      send(run(id) + '/debug/mqtt-sample?device=' + encodeURIComponent(device)).then(json<MqttSample>),
    snapshot: (id: string) => send(run(id) + '/snapshot').then(json<Snapshot>),
    pause: (id: string) => send(run(id) + '/pause', 'POST').then(json<Clock>),
    resume: (id: string) => send(run(id) + '/resume', 'POST').then(json<Clock>),
    step: (id: string, steps = 1) => send(run(id) + '/step', 'POST', { steps }).then(json<Clock>),
    speed: (id: string, speed: number) => send(run(id) + '/speed', 'POST', { speed }).then(json<Clock>),
    writeTag: (id: string, componentId: string, tagName: string, value: number) =>
      send(run(id) + '/tags/' + encodeURIComponent(componentId) + '/' + encodeURIComponent(tagName) + '/write', 'POST', { value })
        .then(json<SnapshotTag>),
    deviceTypes: () => send('/devices/types').then(json<DeviceType[]>),
    // 设备库：库存里的设备实例。
    deviceInstances: (query: { type?: string; state?: string; skip?: number; take?: number } = {}) => {
      const search = new URLSearchParams();
      if (query.type) search.set('type', query.type);
      if (query.state) search.set('state', query.state);
      search.set('skip', String(query.skip ?? 0));
      search.set('take', String(query.take ?? 100));
      return send('/devices?' + search.toString()).then(json<DevicePage>);
    },
    // 按「类型 × 数量」批量创建设备。
    createDevices: (name: string, items: DeviceBatchItem[]) =>
      send('/devices/batch', 'POST', { name, items }).then(json<DeviceInstance[]>),
    assignDevices: (assigneeUserName: string, instanceIds: number[]) =>
      send('/devices/assign', 'POST', { assigneeUserName, instanceIds }).then(json<{ assigned: number }>),
    unassignDevices: (instanceIds: number[]) =>
      send('/devices/assign', 'DELETE', { assigneeUserName: '', instanceIds }).then(json<{ unassigned: number }>),
    deviceAssignments: () => send('/devices/assignments').then(json<DeviceAssignment[]>),
    // 场景：过程底座加若干种设备。展开成实例后就能连接。
    scenes: () => send('/scenes').then(json<Scene[]>),
    scene: (id: number) => send('/scenes/' + id).then(json<Scene>),
    saveScene: (scene: Partial<Scene>, id?: number) =>
      send('/scenes' + (id ? '/' + id : ''), id ? 'PUT' : 'POST', {
        name: scene.name,
        description: scene.description,
        isPublic: scene.isPublic,
        processType: scene.processType,
        processParameters: scene.processParameters,
        devices: scene.devices,
        startTime: scene.startTime,
        stepSeconds: scene.stepSeconds,
        outdoor: scene.outdoor,
        faults: scene.faults,
      }).then(json<Scene>),
    deleteScene: (id: number) => send('/scenes/' + id, 'DELETE'),
    instantiateScene: (id: number, name?: string, mode?: string, persist = true) =>
      send('/scenes/' + id + '/instances', 'POST', { name, mode, persist }).then(json<SceneInstance>),
    // 节点信息：多节点部署时拿到本节点号与对端清单。
    nodeInfo: () => send('/cluster/node').then(json<NodeInfo>),
    // 过程底座的参数元数据：参数表单照它生成，不在前端硬编码一份。
    processType: (type: string) => send('/process-types/' + encodeURIComponent(type)).then(json<ProcessType>),
    // 可用的过程底座类型清单。
    processTypes: () => send('/scenes/process-types').then(json<string[]>),
    sceneInstances: () => send('/scene-instances').then(json<SceneInstance[]>),
    // 共享实例：生成邀请码、凭码加入、看参与者。
    inviteSceneInstance: (id: number) =>
      send('/scene-instances/' + id + '/invite', 'POST', {}).then(json<SceneInvite>),
    joinSceneInstance: (code: string) =>
      send('/scene-instances/join', 'POST', { code }).then(json<SceneInstance>),
    sceneParticipants: (id: number) =>
      send('/scene-instances/' + id + '/participants').then(json<SceneParticipant[]>),
    // 按学生名单批量铺开：设备按顺序连续切分，每人一份。
    distributeDevices: (instanceIds: number[], assignees: string[]) =>
      send('/devices/distribute', 'POST', { instanceIds, assignees })
        .then(json<DeviceDistributeResult>),
    // 共享池：教师点名对外开放（只读）的设备。
    poolDevices: () => send('/devices/pool').then(json<DeviceInstance[]>),
    addToPool: (instanceIds: number[]) =>
      send('/devices/pool', 'POST', { instanceIds }).then(json<{ inPool: number }>),
    removeFromPool: (instanceIds: number[]) =>
      send('/devices/pool', 'DELETE', { instanceIds }).then(json<{ removed: number }>),
    // 学生名单：教师点名用。
    students: () => send('/devices/students').then(json<DeviceStudent[]>),
    // 我自己的设备与点表。
    myDevices: () => send('/my/devices').then(json<MyDevice[]>),
    guide: (id: string) => send(run(id) + '/guide').then(json<ConnectionGuide>),
    // 设备档案：教师巡视时看得到每个点位背后是哪台设备。
    runDevices: (id: string) => send(run(id) + '/devices').then(json<RunDevice[]>),
    // 故障真值：只给教师与管理员，学生拿不到（403）。
    runFaults: (id: string) => send(run(id) + '/faults').then(json<Fault[]>),
    // 实例级写开关：关掉后整个实例是只读工位。
    setWriteEnabled: (id: string, enabled: boolean) =>
      send(run(id) + '/write-enabled', 'POST', { enabled }).then(json<RunAccess>),
    // 接入方式：同网段放行开关与连接令牌。
    access: (id: string) => send(run(id) + '/access').then(json<RunAccess>),
    setSameSubnet: (id: string, enabled: boolean) =>
      send(run(id) + '/same-subnet', 'POST', { enabled }).then(json<RunAccess>),
    issueConnectionToken: (id: string) =>
      send(run(id) + '/connection-token', 'POST', {}).then(json<ConnectionToken>),
    revokeConnectionToken: (id: string) =>
      send(run(id) + '/connection-token', 'DELETE').then(json<RunAccess>),
    injectFault: (
      id: string, componentId: string, tagName: string, kind: FaultKind,
      magnitude: number, durationSeconds?: number) =>
      send(run(id) + '/faults', 'POST', {
        componentId, tagName, kind, magnitude,
        ...(durationSeconds === undefined ? {} : { durationSeconds }),
      }).then(json<Fault>),
    clearFault: (id: string, componentId: string, tagName: string) =>
      send(run(id) + '/faults/' + encodeURIComponent(componentId) + '/' + encodeURIComponent(tagName), 'DELETE'),
    csv: async (id: string) => {
      const result = await send(run(id) + '/wiring?format=csv');
      if (!result.headers.get('content-type')?.includes('text/csv')) throw new Error('未收到 CSV 点表。');
      return result.blob();
    },
  };
}
export type Api = ReturnType<typeof createApi>;
