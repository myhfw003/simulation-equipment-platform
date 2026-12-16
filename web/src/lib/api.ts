export type User = { userName: string; displayName: string; role: 'Admin' | 'Teacher' | 'Student' };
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
};
export type ImportResult = { created: number; skipped: number; failed: number };
export type AuditEntry = {
  occurredAt: string; userId: string; action: string;
  targetType: string; targetId: string; detail: string; ipAddress: string;
};
export type AuditPage = { items: AuditEntry[]; total: number; limit: number; offset: number };

export type ClassroomStudent = { userName: string; displayName: string };
export type ClassroomAssignment = {
  studentUserName: string; claimed: boolean; runId: string | null;
  runState: string | null; endedAt: string | null; interrupted: boolean;
  warningCodes: string[];
};
/** 课堂上的异常提示。 */
export type ClassroomWarning = {
  code: string; lessonTitle: string | null; studentUserName: string;
  runId: string | null; text: string;
};
export type ClassroomLesson = {
  id: number; title: string; snapshotHash: string; publishedAt: string;
  experimentKind: 'heat' | null; assignments: ClassroomAssignment[];
};
export type Classroom = {
  students: ClassroomStudent[]; lessons: ClassroomLesson[]; warnings: ClassroomWarning[];
};
export type ClassroomStopResult = { stopped: number; alreadyStopped: number; notFound: number };

export type Lesson = {
  experimentKind: 'heat' | null;
  id: number; title: string; instructions: string; ownerId: string;
  snapshotHash: string; publishedAt: string; runId: string | null;
};
export type Publication = {
  title: string; instructions: string; studentUserNames: string[];
  sceneTemplateId: number | null; probeMap?: 'A' | 'B' | 'heat';
};
export type Attempt = {
  runId: string; studentUserName: string; startedAt: string; endedAt: string | null;
  observationCount: number; interrupted: boolean;
};
type Experiment = { lessonId: number; experimentKind: 'heat'; attempts: Attempt[] };
export type Trace = { kind: string; tagId: string; elapsedSeconds: number };
export type AttemptDetail = Attempt & { elapsedSeconds: number | null; observations: Trace[]; events: Trace[] };

export type Claim = { lessonId: number; runId: string; snapshotHash: string; reused: boolean };
export type Run = {
  id: string; ownerId: string; name: string; state: string; createdAt: string;
  componentCount: number; stepSeconds: number; simTime: string;
  modbusActivated: boolean; allowedIp: string | null;
};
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
/** 场景里的一种设备。 */
export type SceneDeviceItem = { type: string; count: number; parameters?: Record<string, number> };
/** 场景：过程底座加若干种设备，各有不同数量。 */
export type Scene = {
  id: number; name: string; description: string; ownerId: string;
  processType: string; processParameters: Record<string, number>;
  devices: SceneDeviceItem[]; startTime: string; stepSeconds: number;
  createdAt: string; updatedAt: string;
};
/** 场景实例里的一台设备。 */
export type SceneInstanceDevice = { serialNumber: string; type: string; displayName: string };
/** 一次展开的场景实例。 */
export type SceneInstance = {
  id: number; sceneId: number; name: string; ownerId: string; mode: string;
  runId: string; devices: SceneInstanceDevice[]; running: boolean; createdAt: string;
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

export async function login(userName: string, password: string) {
  const response = await request('/auth/login', 'POST', { userName, password });
  if (response.status === 401) throw new Error('用户名或密码不正确。');
  if (!response.ok) throw new Error('登录失败，请稍后重试。');
  return json<User>(response);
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
    templates: () => send('/scene-templates').then(json<Template[]>),
    // 模板的完整内容：组件、参数、连线、寄存器绑定与故障声明。
    template: (id: number) => send('/scene-templates/' + id).then(json<SceneTemplate>),
    createTemplate: (data: SceneTemplate) => send('/scene-templates', 'POST', data).then(json<Template>),
    updateTemplate: (id: number, data: SceneTemplate) =>
      send('/scene-templates/' + id, 'PUT', data).then(json<Template>),
    deleteTemplate: (id: number) => send('/scene-templates/' + id, 'DELETE'),
    // 课堂总览：学生名册与各课次的状态；批量收尾用 stopRuns。
    classroom: () => send('/classroom').then(json<Classroom>),
    // 账号与审计（管理员）。
    adminUsers: () => send('/admin/users').then(json<AdminUser[]>),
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
    stopRuns: (runIds: string[]) =>
      send('/classroom/stop', 'POST', { runIds }).then(json<ClassroomStopResult>),
    lessons: () => send('/lessons').then(json<Lesson[]>),
    publish: (data: Publication) => send('/lessons', 'POST', data).then(json<Lesson>),
    claim: (id: number) => send('/lessons/' + id + '/claim', 'POST').then(json<Claim>),
    experiment: (lessonId: number) => send('/lessons/' + lessonId + '/experiment').then(json<Experiment>),
    attempt: (lessonId: number, runId: string) =>
      send('/lessons/' + lessonId + '/experiment/attempts/' + encodeURIComponent(runId)).then(json<AttemptDetail>),
    detail: (id: string) => send(run(id)).then(json<Run>),
    // 自由练习：不传 sceneTemplateId 时用内置的温室教学箱场景。
    createRun: (name: string) => send('/runs', 'POST', { name }).then(json<Run>),
    // 学生只返回自己的实例；教师与管理员返回全部，可用 owner 过滤。
    runs: (owner?: string) => send('/runs' + (owner ? '?owner=' + encodeURIComponent(owner) : '')).then(json<Run[]>),
    connection: (id: string) => send(run(id) + '/connection-info').then(json<Connection>),
    // 展示地址用这个：只取端口与地址，不把 MQTT 口令带回浏览器。
    endpoints: (id: string) => send(run(id) + '/endpoints').then(json<Endpoints>),
    toggle: (id: string, active: boolean) =>
      send(run(id) + (active ? '/activate' : '/deactivate'), 'POST')
        .then(json<{ runId: string; port: number; activated: boolean; allowedIp: string | null }>),
    stop: (id: string) => send(run(id) + '/stop', 'POST'),
    wiring: (id: string) => send(run(id) + '/wiring').then(json<Wiring>),
    snapshot: (id: string) => send(run(id) + '/snapshot').then(json<Snapshot>),
    pause: (id: string) => send(run(id) + '/pause', 'POST').then(json<Clock>),
    resume: (id: string) => send(run(id) + '/resume', 'POST').then(json<Clock>),
    step: (id: string, steps = 1) => send(run(id) + '/step', 'POST', { steps }).then(json<Clock>),
    speed: (id: string, speed: number) => send(run(id) + '/speed', 'POST', { speed }).then(json<Clock>),
    writeTag: (id: string, componentId: string, tagName: string, value: number) =>
      send(run(id) + '/tags/' + encodeURIComponent(componentId) + '/' + encodeURIComponent(tagName) + '/write', 'POST', { value })
        .then(json<SnapshotTag>),
    deviceTypes: () => send('/component-types').then(json<DeviceType[]>),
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
        processType: scene.processType,
        processParameters: scene.processParameters,
        devices: scene.devices,
        startTime: scene.startTime,
        stepSeconds: scene.stepSeconds,
      }).then(json<Scene>),
    deleteScene: (id: number) => send('/scenes/' + id, 'DELETE'),
    instantiateScene: (id: number, name?: string, mode?: string) =>
      send('/scenes/' + id + '/instances', 'POST', { name, mode }).then(json<SceneInstance>),
    sceneInstances: () => send('/scene-instances').then(json<SceneInstance[]>),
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
    // 我自己的设备与点表。
    myDevices: () => send('/my/devices').then(json<MyDevice[]>),
    guide: (id: string) => send(run(id) + '/guide').then(json<ConnectionGuide>),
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
