namespace SimYard.Host.Contracts;

/// <summary>运行实例摘要。</summary>
/// <param name="Id">实例 Id。</param>
/// <param name="Name">实例名称。</param>
/// <param name="State">状态，如 Running / Paused / Stopped。</param>
/// <param name="CreatedAt">创建时间。</param>
public sealed record RunSummary(string Id, string Name, string State, DateTimeOffset CreatedAt);

/// <summary>登录请求。</summary>
/// <param name="UserName">登录名。</param>
/// <param name="Password">密码。</param>
public sealed record LoginRequest(string UserName, string Password);

/// <summary>开发演示账号（仅 <c>Demo:Enabled=true</c> 时出现在登录页）。</summary>
/// <param name="UserName">登录名。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="Role">角色：Student / Teacher / Admin。</param>
/// <param name="Password">演示口令，点击直接填入并登录。</param>
public sealed record DemoAccountDto(string UserName, string DisplayName, string Role, string Password);

/// <summary>用户信息。</summary>
/// <param name="UserName">登录名。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="Role">角色：Admin / Teacher / Student。</param>
public sealed record UserDto(string UserName, string DisplayName, string Role);

/// <summary>一条审计记录。</summary>
/// <param name="OccurredAt">发生时间。</param>
/// <param name="UserId">操作者。</param>
/// <param name="Action">操作名。</param>
/// <param name="TargetType">对象类型。</param>
/// <param name="TargetId">对象 Id。</param>
/// <param name="Detail">补充说明。</param>
/// <param name="IpAddress">来源 IP。</param>
public sealed record AuditEntryDto(
    DateTimeOffset OccurredAt,
    string UserId,
    string Action,
    string TargetType,
    string TargetId,
    string Detail,
    string IpAddress);

/// <summary>场景模板摘要。</summary>
/// <param name="Id">模板 Id。</param>
/// <param name="Name">模板名称。</param>
/// <param name="SchemaVersion">数据结构版本。</param>
/// <param name="OwnerId">创建者。</param>
/// <param name="IsPublic">是否对所有学生可见。</param>
/// <param name="UpdatedAt">最后修改时间。</param>
public sealed record SceneTemplateSummary(
    int Id,
    string Name,
    int SchemaVersion,
    string OwnerId,
    bool IsPublic,
    DateTimeOffset UpdatedAt);

/// <summary>运行实例详情。</summary>
/// <param name="Id">实例 Id。</param>
/// <param name="Name">实例名称。</param>
/// <param name="State">状态。</param>
/// <param name="OwnerId">归属用户。</param>
/// <param name="CreatedAt">创建时间。</param>
/// <param name="ComponentCount">场景组件数。</param>
/// <param name="StepSeconds">仿真步长（秒）。</param>
/// <param name="SimTime">当前仿真时刻。</param>
/// <param name="ModbusActivated">Modbus 端口是否已激活。</param>
/// <param name="AllowedIp">允许连接的来源 IP。</param>
/// <param name="CanOperate">查看者能不能像归属者一样操作：归属者或共享实例的参与者。</param>
public sealed record RunDetail(
    string Id,
    string Name,
    string State,
    string OwnerId,
    DateTimeOffset CreatedAt,
    int ComponentCount,
    double StepSeconds,
    DateTimeOffset SimTime,
    bool ModbusActivated,
    string? AllowedIp,
    bool CanOperate = false,
    int NodeId = 0);

/// <summary>Modbus 连接激活状态。</summary>
/// <param name="RunId">实例 Id。</param>
/// <param name="Port">Modbus 端口。</param>
/// <param name="Activated">是否正在监听。</param>
/// <param name="AllowedIp">允许连接的来源 IP。</param>
public sealed record ConnectionActivationDto(string RunId, int Port, bool Activated, string? AllowedIp, int UnitId = 1, int NodeId = 0);

/// <summary>实例的接入方式。</summary>
/// <param name="RunId">实例 Id。</param>
/// <param name="SameSubnetAllowed">是否放行受信任网段内的来源地址。</param>
/// <param name="HasConnectionToken">是否已经签发过连接令牌。</param>
/// <param name="ConnectionTokenCreatedAt">连接令牌的签发时刻。没有令牌时为 null。</param>
/// <param name="TrustedCidrs">受信任网段清单，由部署方配置。</param>
/// <param name="WriteEnabled">实例是否允许写入。关掉时是只读工位。</param>
public sealed record RunAccessDto(
    string RunId,
    bool SameSubnetAllowed,
    bool HasConnectionToken,
    DateTimeOffset? ConnectionTokenCreatedAt,
    IReadOnlyList<string> TrustedCidrs,
    bool WriteEnabled = true);

/// <summary>开关实例写权限的请求。</summary>
/// <param name="Enabled">true 表示允许写入。</param>
public sealed record WriteEnabledRequest(bool Enabled);

/// <summary>实例里的一台设备：设备档案，不是实时读数。</summary>
/// <param name="ComponentId">场景内的组件 Id。</param>
/// <param name="SerialNumber">序列号。</param>
/// <param name="Type">设备类型名。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="Manufacturer">厂商。</param>
/// <param name="Model">型号。</param>
public sealed record RunDeviceDto(
    string ComponentId,
    string SerialNumber,
    string Type,
    string DisplayName,
    string Manufacturer,
    string Model);

/// <summary>一个可调参数的元数据。</summary>
/// <param name="Name">参数名。存参数用的键。</param>
/// <param name="DisplayName">显示名。界面与文档用它。</param>
/// <param name="Kind">参数类型：数值 <c>number</c>，枚举 <c>enum</c>。</param>
/// <param name="Unit">单位。</param>
/// <param name="DefaultNumber">数值参数的默认值。</param>
/// <param name="DefaultText">枚举参数的默认选项。</param>
/// <param name="Min">下限，null 表示不限。</param>
/// <param name="Max">上限，null 表示不限。</param>
/// <param name="Options">枚举可选值。</param>
/// <param name="Description">说明。写给用这个界面的人看。</param>
public sealed record ProcessParameterDto(
    string Name,
    string DisplayName,
    string Kind,
    string Unit,
    double? DefaultNumber,
    string? DefaultText,
    double? Min,
    double? Max,
    IReadOnlyList<string> Options,
    string Description);

/// <summary>一个过程底座的元数据。</summary>
/// <param name="Type">类型名。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="Category">分类。</param>
/// <param name="Parameters">可调参数清单。</param>
public sealed record ProcessTypeDto(
    string Type,
    string DisplayName,
    string Category,
    IReadOnlyList<ProcessParameterDto> Parameters);

/// <summary>签发的连接令牌。明文只显示这一次。</summary>
/// <param name="RunId">实例 Id。</param>
/// <param name="Token">令牌明文。服务端只留哈希，丢了就重新签发。</param>
/// <param name="CreatedAt">签发时刻。</param>
public sealed record ConnectionTokenDto(string RunId, string Token, DateTimeOffset CreatedAt);

/// <summary>开关同网段接入的请求。</summary>
/// <param name="Enabled">true 表示放行受信任网段内的来源地址。</param>
public sealed record SameSubnetRequest(bool Enabled);

/// <summary>凭令牌换准入的请求。</summary>
/// <param name="Token">连接令牌明文。</param>
public sealed record RedeemConnectionRequest(string Token);

/// <summary>凭令牌换来的连接包。</summary>
/// <param name="RunId">实例 Id。</param>
/// <param name="Name">实例名称。</param>
/// <param name="Host">Modbus 服务器地址。</param>
/// <param name="Port">Modbus 端口。</param>
/// <param name="UnitId">站号。</param>
/// <param name="Groups">设备组：站号、设备与点表。</param>
/// <param name="CSharp">C# 客户端示例。</param>
/// <param name="Python">Python 客户端示例。</param>
public sealed record ConnectionGrantDto(
    string RunId,
    string Name,
    string Host,
    int Port,
    int UnitId,
    IReadOnlyList<GuideDeviceGroup> Groups,
    string CSharp,
    string Python);

/// <summary>点位当前值。</summary>
/// <param name="ComponentId">组件 Id。</param>
/// <param name="TagName">点位名。</param>
/// <param name="Value">工程值。</param>
/// <param name="Quality">质量戳。</param>
/// <param name="Timestamp">仿真时刻。</param>
public sealed record TagValueDto(
    string ComponentId,
    string TagName,
    double Value,
    string Quality,
    DateTimeOffset Timestamp);

/// <summary>连接信息。</summary>
/// <param name="Host">服务器地址。</param>
/// <param name="Port">Modbus TCP 端口。</param>
/// <param name="UnitId">Modbus 单元号。</param>
/// <param name="MqttHost">MQTT 服务器地址。</param>
/// <param name="MqttPort">MQTT 端口。</param>
/// <param name="MqttTopicPrefix">可访问的主题前缀，不含凭据。</param>
/// <param name="MqttUserName">MQTT 用户名。</param>
/// <param name="MqttPassword">MQTT 密码。</param>
public sealed record ConnectionInfoDto(
    string Host,
    int Port,
    int UnitId,
    string MqttHost,
    int MqttPort,
    string? MqttUserName,
    string? MqttPassword,
    string MqttTopicPrefix,
    int NodeId = 0);

/// <summary>实例列表的一页。</summary>
/// <param name="Items">当前页的实例。</param>
/// <param name="Total">筛选后的总数。</param>
/// <param name="Skip">跳过的条数。</param>
/// <param name="Take">本页最多条数。</param>
public sealed record RunPageDto(IReadOnlyList<RunDetail> Items, int Total, int Skip, int Take);

/// <summary>多节点配置：节点号、对外地址与其它节点清单。</summary>
public sealed record ClusterOptions(int NodeId, string PublicUrl, string SharedSecret, IReadOnlyList<ClusterPeer> Peers);

/// <summary>其它节点：节点号与 API 地址。</summary>
public sealed record ClusterPeer(int NodeId, string Url);

/// <summary>跨节点汇总列表里的一条实例。</summary>
public sealed record ClusterRunItem(
    int NodeId, string NodeUrl, string RunId, string Name, string OwnerId, string State, DateTimeOffset CreatedAt, string SimTime);

/// <summary>某个节点汇总失败的原因（不可达、超时等）。</summary>
public sealed record ClusterNodeError(int NodeId, string NodeUrl, string Message);

/// <summary>跨节点汇总的实例列表。</summary>
public sealed record ClusterRunsDto(int LocalNodeId, IReadOnlyList<ClusterRunItem> Items, IReadOnlyList<ClusterNodeError> Errors);

/// <summary>远端节点 GET /api/runs 返回的条目（只取汇总需要的字段）。</summary>
public sealed record ClusterRemoteRun(string Id, string Name, string OwnerId, string State, DateTimeOffset CreatedAt, string SimTime);

/// <summary>节点信息：多节点部署时用于核对节点身份与容量。</summary>
/// <param name="NodeId">节点号；0 表示单节点（实例 Id 不带节点号）。</param>
/// <param name="PublicUrl">对外 API 地址（Cluster:PublicUrl）；未配置为空串。</param>
/// <param name="ModbusPublicHost">Modbus 对外主机。</param>
/// <param name="MqttPublicHost">MQTT 对外主机。</param>
/// <param name="PublishedInstances">当前已发布（运行中或暂停）的实例数。</param>
/// <param name="MaxTotalRuns">单节点实例上限（0 为不限）。</param>
/// <param name="ModbusPortCount">网关端口数。</param>
/// <param name="ModbusCapacity">网关理论容量（端口数 × 247）。</param>
/// <param name="ModbusReserved">已预留槽位的实例数。</param>
public sealed record NodeInfoDto(
    int NodeId,
    string PublicUrl,
    string ModbusPublicHost,
    string MqttPublicHost,
    int PublishedInstances,
    int MaxTotalRuns,
    int ModbusPortCount,
    int ModbusCapacity,
    int ModbusReserved,
    IReadOnlyList<ClusterPeer>? Peers = null);

/// <summary>批量操作请求：实例 Id 列表。</summary>
/// <param name="RunIds">要操作的实例 Id。</param>
public sealed record BatchRunsRequest(IReadOnlyList<string> RunIds);

/// <summary>批量激活的一项结果。</summary>
/// <param name="RunId">实例 Id。</param>
/// <param name="Ok">是否激活成功。</param>
/// <param name="Port">Modbus 端口。</param>
/// <param name="UnitId">站号。</param>
/// <param name="Error">失败原因；成功时为 null。</param>
public sealed record BatchActivateItem(string RunId, bool Ok, int? Port, int? UnitId, string? Error);

/// <summary>批量停止的一项结果。</summary>
/// <param name="RunId">实例 Id。</param>
/// <param name="Ok">是否停止成功（已停止也算成功）。</param>
/// <param name="Error">失败原因；成功时为 null。</param>
public sealed record BatchStopItem(string RunId, bool Ok, string? Error);

/// <summary>批量导出的连接信息（含 MQTT 凭据，只在登录态下返回）。</summary>
/// <param name="RunId">实例 Id。</param>
/// <param name="Name">实例名称。</param>
/// <param name="ModbusHost">Modbus 对外地址。</param>
/// <param name="Port">Modbus 端口。</param>
/// <param name="UnitId">站号。</param>
/// <param name="MqttHost">MQTT 对外地址。</param>
/// <param name="MqttPort">MQTT 端口。</param>
/// <param name="MqttUserName">MQTT 用户名。</param>
/// <param name="MqttPassword">MQTT 密码。</param>
/// <param name="MqttTopicPrefix">主题前缀。</param>
public sealed record BatchConnectionInfoItem(
    string RunId,
    string Name,
    string ModbusHost,
    int Port,
    int UnitId,
    string MqttHost,
    int MqttPort,
    string? MqttUserName,
    string? MqttPassword,
    string MqttTopicPrefix);

/// <summary>仿真时钟状态。</summary>
/// <param name="RunId">实例 Id。</param>
/// <param name="State">实例状态，如 Running / Paused / Stopped。</param>
/// <param name="Speed">倍速，1 为正常。</param>
/// <param name="Paused">时钟是否暂停。</param>
/// <param name="ElapsedSeconds">已推进的仿真时长（秒）。</param>
/// <param name="StepSeconds">仿真步长（秒）。</param>
/// <param name="SimTime">当前仿真时刻。</param>
public sealed record ClockDto(
    string RunId,
    string State,
    double Speed,
    bool Paused,
    double ElapsedSeconds,
    double StepSeconds,
    DateTimeOffset SimTime);

/// <summary>场景里的一个组件。</summary>
/// <param name="Id">组件 Id。</param>
/// <param name="Type">组件类型名。</param>
/// <param name="DisplayName">显示名；类型注册表补齐前先显示类型名。</param>
public sealed record ComponentDto(string Id, string Type, string DisplayName);

/// <summary>快照里的一个点位：定义与当前值放在一起，界面不需要再查一次定义。</summary>
/// <param name="ComponentId">组件 Id。</param>
/// <param name="TagName">点位名。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="Unit">单位。</param>
/// <param name="Access">读写方向：Read / Write / ReadWrite。</param>
/// <param name="Semantic">语义角色：Measurement / Setpoint / Status / Quality。</param>
/// <param name="Value">工程值。</param>
/// <param name="Quality">质量戳：Good / Bad / Uncertain。</param>
/// <param name="Min">量程下限。</param>
/// <param name="Max">量程上限。</param>
/// <param name="Timestamp">最近更新的仿真时刻。</param>
public sealed record SnapshotTagDto(
    string ComponentId,
    string TagName,
    string DisplayName,
    string Unit,
    string Access,
    string Semantic,
    double Value,
    string Quality,
    double Min,
    double Max,
    DateTimeOffset Timestamp);

/// <summary>实例快照：组件清单与全部点位的当前值。</summary>
/// <param name="RunId">实例 Id。</param>
/// <param name="State">实例状态。</param>
/// <param name="Speed">倍速。</param>
/// <param name="Paused">时钟是否暂停。</param>
/// <param name="ElapsedSeconds">已推进的仿真时长（秒）。</param>
/// <param name="SimTime">当前仿真时刻。</param>
/// <param name="StepSeconds">仿真步长（秒）。</param>
/// <param name="Components">组件清单。</param>
/// <param name="Tags">全部点位的当前值。</param>
public sealed record RunSnapshotDto(
    string RunId,
    string State,
    double Speed,
    bool Paused,
    double ElapsedSeconds,
    DateTimeOffset SimTime,
    double StepSeconds,
    IReadOnlyList<ComponentDto> Components,
    IReadOnlyList<SnapshotTagDto> Tags);

/// <summary>单步推进的请求。</summary>
/// <param name="Steps">推进步数，1~1000，默认 1。</param>
public sealed record StepRequest(int? Steps = null);

/// <summary>调速的请求。</summary>
/// <param name="Speed">倍速，0.1~60。</param>
public sealed record SpeedRequest(double Speed = 1);

/// <summary>写入点位的请求。</summary>
/// <param name="Value">工程值。</param>
public sealed record WriteTagRequest(double Value);

/// <summary>实例的对外端点：不含任何凭据。</summary>
/// <param name="Host">服务器地址。</param>
/// <param name="Port">Modbus TCP 端口。</param>
/// <param name="UnitId">Modbus 单元号。</param>
/// <param name="MqttHost">MQTT 服务器地址。</param>
/// <param name="MqttPort">MQTT 端口。</param>
/// <param name="MqttTopicPrefix">可访问的主题前缀，不含凭据。</param>
public sealed record RunEndpointsDto(
    string Host, int Port, int UnitId, string MqttHost, int MqttPort, string MqttTopicPrefix);

/// <summary>注入故障的请求。</summary>
/// <param name="ComponentId">组件 Id。</param>
/// <param name="TagName">点位名。必须是该组件的测量点位。</param>
/// <param name="Kind">故障种类：<c>offline</c> / <c>stuck</c> / <c>drift</c> / <c>noise</c>。</param>
/// <param name="Magnitude">幅度。漂移为每秒偏差，噪声为标准差。</param>
/// <param name="DurationSeconds">持续时长（秒）。缺省表示直到实例停止。</param>
/// <param name="Seed">噪声随机种子。缺省按组件与点位派生。</param>
public sealed record FaultInjectionRequest(
    string ComponentId,
    string TagName,
    string Kind,
    double Magnitude = 0,
    double? DurationSeconds = null,
    ulong Seed = 0);

/// <summary>当前生效或已登记的故障规则。</summary>
/// <param name="ComponentId">组件 Id。</param>
/// <param name="TagName">点位名。</param>
/// <param name="Kind">故障种类。</param>
/// <param name="StartSeconds">生效时刻，仿真起点后的秒数。</param>
/// <param name="EndSeconds">失效时刻。</param>
/// <param name="Magnitude">幅度。</param>
/// <param name="InjectedAtSeconds">注入时刻的仿真秒数。模板声明的故障为 0。</param>
public sealed record FaultDto(
    string ComponentId,
    string TagName,
    string Kind,
    double StartSeconds,
    double EndSeconds,
    double Magnitude,
    double InjectedAtSeconds);

/// <summary>实时推送：一个点位的当前值。</summary>
/// <param name="ComponentId">组件 Id。</param>
/// <param name="TagName">点位名。</param>
/// <param name="Value">工程值。</param>
/// <param name="Quality">质量戳：Good / Bad / Uncertain。</param>
/// <param name="Timestamp">最近更新的仿真时刻。</param>
public sealed record TagStateDto(
    string ComponentId,
    string TagName,
    double Value,
    string Quality,
    DateTimeOffset Timestamp);

/// <summary>实时推送：点位增量。一批里的点位是同一个推送间隔内变化的。</summary>
/// <param name="RunId">实例 Id。</param>
/// <param name="SimTime">推送时刻的仿真时刻。</param>
/// <param name="ElapsedSeconds">已推进的仿真时长（秒）。</param>
/// <param name="Tags">变化的点位。</param>
public sealed record TagsChangedDto(
    string RunId,
    DateTimeOffset SimTime,
    double ElapsedSeconds,
    IReadOnlyList<TagStateDto> Tags);

/// <summary>实时推送：时钟与实例状态。</summary>
/// <param name="RunId">实例 Id。</param>
/// <param name="State">实例状态。</param>
/// <param name="Speed">倍速。</param>
/// <param name="Paused">时钟是否暂停。</param>
/// <param name="SimTime">当前仿真时刻。</param>
/// <param name="ElapsedSeconds">已推进的仿真时长（秒）。</param>
public sealed record RunStateChangedDto(
    string RunId,
    string State,
    double Speed,
    bool Paused,
    DateTimeOffset SimTime,
    double ElapsedSeconds);

/// <summary>实时推送：领域事件（故障发生、越阈、模式切换等）。</summary>
/// <param name="RunId">实例 Id。</param>
/// <param name="Kind">事件种类。</param>
/// <param name="ComponentId">组件 Id。</param>
/// <param name="TagName">点位名。</param>
/// <param name="StepCount">事件发生时的步数。</param>
/// <param name="SimTime">事件发生时的仿真时刻。</param>
public sealed record RunEventDto(
    string RunId,
    string Kind,
    string ComponentId,
    string TagName,
    long StepCount,
    DateTimeOffset SimTime);

/// <summary>课堂总览里的一个学生。</summary>
/// <param name="UserName">登录名。</param>
/// <param name="DisplayName">显示名。</param>
public sealed record ClassroomStudentDto(string UserName, string DisplayName);

/// <summary>课堂总览里的一条异常提示。</summary>
/// <param name="Code">异常代码：never-activated / idle-timeout / interrupted / quota-full。</param>
/// <param name="LessonTitle">所属课次标题。与课次无关的提示（如配额已满）为空。</param>
/// <param name="StudentUserName">学生登录名。</param>
/// <param name="RunId">相关实例 Id，没有时为空。</param>
/// <param name="Text">给教师看的一句话说明。</param>
public sealed record ClassroomWarningDto(
    string Code,
    string? LessonTitle,
    string StudentUserName,
    string? RunId,
    string Text);

/// <summary>课堂总览里某个课次下某个学生的状态。</summary>
/// <param name="StudentUserName">学生登录名。</param>
/// <param name="Claimed">是否领取过。</param>
/// <param name="RunId">实例 Id。已停止的实例不再保留，此处可能是历史 Id。</param>
/// <param name="RunState">实例状态：Running / Paused / 已结束 / 未领取。</param>
/// <param name="EndedAt">结束时刻。</param>
/// <param name="Interrupted">是否被中断。</param>
/// <param name="WarningCodes">该学生在此课次下的异常代码。</param>
public sealed record ClassroomAssignmentDto(
    string StudentUserName,
    bool Claimed,
    string? RunId,
    string? RunState,
    DateTimeOffset? EndedAt,
    bool Interrupted,
    IReadOnlyList<string> WarningCodes);

/// <summary>课堂总览里的一个课次。</summary>
/// <param name="Id">课次 Id。</param>
/// <param name="Title">标题。</param>
/// <param name="SnapshotHash">场景版本摘要。</param>
/// <param name="PublishedAt">发布时间。</param>
/// <param name="ExperimentKind">实验类型标识。普通课次为 null。</param>
/// <param name="Assignments">名单里每个学生的状态。</param>
public sealed record ClassroomLessonDto(
    int Id,
    string Title,
    string SnapshotHash,
    DateTimeOffset PublishedAt,
    string? ExperimentKind,
    IReadOnlyList<ClassroomAssignmentDto> Assignments);

/// <summary>课堂总览：学生名册与各课次的状态。</summary>
/// <param name="Students">可选的学生名册（已启用）。</param>
/// <param name="Lessons">发布者自己的课次。</param>
/// <param name="Warnings">课堂上的异常提示，按课次与学生展开。</param>
public sealed record ClassroomDto(
    IReadOnlyList<ClassroomStudentDto> Students,
    IReadOnlyList<ClassroomLessonDto> Lessons,
    IReadOnlyList<ClassroomWarningDto> Warnings);

/// <summary>批量停止的请求。</summary>
/// <param name="RunIds">要停止的实例 Id。</param>
public sealed record ClassroomStopRequest(IReadOnlyList<string> RunIds);

/// <summary>批量停止的结果。</summary>
/// <param name="Stopped">实际停止的实例数。</param>
/// <param name="AlreadyStopped">本来就已经停了。</param>
/// <param name="NotFound">找不到的实例（可能已停止并被回收）。</param>
public sealed record ClassroomStopResultDto(int Stopped, int AlreadyStopped, int NotFound);

/// <summary>账号管理的账号条目。</summary>
/// <param name="UserName">登录名。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="Role">角色：Admin / Teacher / Student。</param>
/// <param name="IsActive">是否启用。停用后不能登录，已登录会话在下一次请求时失效。</param>
/// <param name="CreatedAt">创建时间。</param>
/// <param name="Source">来源，如「导入」或「初始化」。</param>
public sealed record AdminUserDto(
    string UserName,
    string DisplayName,
    string Role,
    bool IsActive,
    DateTimeOffset CreatedAt,
    string Source,
    int? RunQuota = null);

/// <summary>管理员为某账号单独设定运行实例上限。</summary>
/// <param name="MaxRuns">实例上限；0 表示不限；null 表示恢复沿用全局默认。</param>
public sealed record SetRunQuotaRequest(int? MaxRuns);

/// <summary>审计查询的结果。</summary>
/// <param name="Items">本页记录。</param>
/// <param name="Total">符合条件的总条数。</param>
/// <param name="Limit">每页条数。</param>
/// <param name="Offset">起始偏移。</param>
public sealed record AuditPageDto(
    IReadOnlyList<AuditEntryDto> Items,
    int Total,
    int Limit,
    int Offset);

/// <summary>管理员重置口令的请求。</summary>
/// <param name="NewPassword">新口令，至少 12 位。</param>
public sealed record ResetPasswordRequest(string NewPassword);

/// <summary>管理员新建单个账号的请求。</summary>
/// <param name="UserName">登录名。区分大小写，唯一。</param>
/// <param name="DisplayName">显示名。留空则用登录名。</param>
/// <param name="Password">初始口令，至少 12 位。</param>
/// <param name="Role">角色：Admin / Teacher / Student。</param>
public sealed record CreateUserRequest(
    string UserName,
    string DisplayName,
    string Password,
    string Role);

/// <summary>设备实例摘要。</summary>
/// <param name="Id">设备 Id。</param>
/// <param name="Type">设备类型名。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="SerialNumber">序列号，全局唯一。</param>
/// <param name="Manufacturer">厂商。</param>
/// <param name="Model">型号。</param>
/// <param name="State">状态：Available / Assigned / Retired。</param>
/// <param name="OwnerId">创建者登录名。</param>
/// <param name="Seed">噪声种子。</param>
/// <param name="Calibration">逐点位的校准偏差。</param>
/// <param name="CreatedAt">创建时间。</param>
public sealed record DeviceSummary(
    int Id,
    string Type,
    string DisplayName,
    string SerialNumber,
    string Manufacturer,
    string Model,
    string State,
    string OwnerId,
    long Seed,
    IReadOnlyDictionary<string, double> Calibration,
    DateTimeOffset CreatedAt);

/// <summary>批量创建里的一项。</summary>
/// <param name="Type">设备类型名。</param>
/// <param name="Count">数量。</param>
/// <param name="Parameters">该类型的参数覆盖，应用于这一项的全部设备。</param>
public sealed record DeviceBatchItemDto(
    string Type,
    int Count,
    IReadOnlyDictionary<string, double>? Parameters = null);

/// <summary>批量创建设备的请求。</summary>
/// <param name="Name">批次名称，留空则用类型名拼。</param>
/// <param name="Items">批量项。</param>
public sealed record DeviceBatchRequest(string? Name, IReadOnlyList<DeviceBatchItemDto> Items);

/// <summary>设备配方摘要。</summary>
/// <param name="Id">配方 Id。</param>
/// <param name="Name">配方名称。</param>
/// <param name="OwnerId">创建者登录名。</param>
/// <param name="Items">配方项。</param>
/// <param name="UpdatedAt">最后修改时间。</param>
public sealed record DeviceRecipeSummary(
    int Id,
    string Name,
    string OwnerId,
    IReadOnlyList<DeviceBatchItemDto> Items,
    DateTimeOffset UpdatedAt);

/// <summary>保存配方的请求。</summary>
/// <param name="Name">配方名称。</param>
/// <param name="Items">配方项。</param>
public sealed record DeviceRecipeRequest(string Name, IReadOnlyList<DeviceBatchItemDto> Items);

/// <summary>设备指派请求。</summary>
/// <param name="AssigneeUserName">被指派的学生登录名。</param>
/// <param name="InstanceIds">设备 Id。</param>
public sealed record DeviceAssignRequest(string AssigneeUserName, IReadOnlyList<int> InstanceIds);

/// <summary>按学生批量铺开设备的请求。</summary>
/// <param name="InstanceIds">设备 Id。设备按 Id 升序连续切分给学生。</param>
/// <param name="Assignees">学生登录名，按顺序领设备。设备不够时排在后面的人分不到。</param>
public sealed record DeviceDistributeRequest(
    IReadOnlyList<int> InstanceIds, IReadOnlyList<string> Assignees);

/// <summary>一个学生分到的设备。</summary>
/// <param name="Assignee">学生登录名。</param>
/// <param name="Count">分到的台数。</param>
/// <param name="SerialNumbers">分到的设备序列号。</param>
public sealed record DeviceDistributeItemDto(
    string Assignee, int Count, IReadOnlyList<string> SerialNumbers);

/// <summary>批量铺开的结果。</summary>
/// <param name="Items">每个学生分到了什么。</param>
/// <param name="Unassigned">没分到设备的学生登录名。</param>
public sealed record DeviceDistributeResultDto(
    IReadOnlyList<DeviceDistributeItemDto> Items, IReadOnlyList<string> Unassigned);

/// <summary>学生名单里的一项。</summary>
/// <param name="UserName">登录名。</param>
/// <param name="DisplayName">显示名。</param>
public sealed record DeviceStudentDto(string UserName, string DisplayName);

/// <summary>一条设备指派。</summary>
/// <param name="InstanceId">设备 Id。</param>
/// <param name="SerialNumber">序列号。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="Type">设备类型名。</param>
/// <param name="AssigneeUserName">被指派的学生登录名。</param>
public sealed record DeviceAssignmentDto(
    int InstanceId,
    string SerialNumber,
    string DisplayName,
    string Type,
    string AssigneeUserName);

/// <summary>学生看到的一台设备。</summary>
/// <param name="InstanceId">设备 Id。</param>
/// <param name="SerialNumber">序列号。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="Type">设备类型名。</param>
/// <param name="Manufacturer">厂商。</param>
/// <param name="Model">型号。</param>
/// <param name="Shared">是否为共享设备。共享设备只读。</param>
/// <param name="UnitId">站号。</param>
/// <param name="Points">点表。</param>
public sealed record MyDeviceDto(
    int InstanceId,
    string SerialNumber,
    string DisplayName,
    string Type,
    string Manufacturer,
    string Model,
    bool Shared,
    int UnitId,
    IReadOnlyList<DevicePointDto> Points);

/// <summary>点表里的一行。</summary>
/// <param name="ComponentId">场景内的组件 Id。</param>
/// <param name="TagName">点位名。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="Unit">工程单位。</param>
/// <param name="DataType">协议上的数据类型。</param>
/// <param name="Access">读写方向。</param>
/// <param name="Area">寄存器区。</param>
/// <param name="DisplayAddress">学生看到的地址，如 40001。</param>
/// <param name="WordCount">占几个寄存器。</param>
/// <param name="Scale">换算系数。</param>
/// <param name="Offset">换算偏置。</param>
public sealed record DevicePointDto(
    string ComponentId,
    string TagName,
    string DisplayName,
    string Unit,
    string DataType,
    string Access,
    string Area,
    int DisplayAddress,
    int WordCount,
    double Scale,
    double Offset);

/// <summary>共享池操作请求。</summary>
/// <param name="InstanceIds">设备 Id。</param>
public sealed record DevicePoolRequest(IReadOnlyList<int> InstanceIds);

/// <summary>连接指南。学生照着这份就能连上自己的设备。</summary>
/// <param name="RunId">运行实例 Id。</param>
/// <param name="Protocol">协议，如 modbus-tcp。</param>
/// <param name="Host">服务器地址。</param>
/// <param name="Port">服务器端口。</param>
/// <param name="Groups">设备组：站号、设备与点表。</param>
/// <param name="MqttHost">MQTT 服务器地址。</param>
/// <param name="MqttPort">MQTT 服务器端口。</param>
/// <param name="MqttUserName">MQTT 用户名。</param>
/// <param name="MqttTopicPrefix">MQTT 主题前缀。</param>
/// <param name="CSharp">C# 客户端示例，填好了地址与站号。</param>
/// <param name="Python">Python 客户端示例，填好了地址与站号。</param>
public sealed record ConnectionGuide(
    string RunId,
    string Protocol,
    string Host,
    int Port,
    IReadOnlyList<GuideDeviceGroup> Groups,
    string MqttHost,
    int MqttPort,
    string? MqttUserName,
    string MqttTopicPrefix,
    string CSharp,
    string Python);

/// <summary>指南里的一个设备组：一个站号。</summary>
/// <param name="UnitId">站号。</param>
/// <param name="Writable">是否可写。共享设备为 false。</param>
/// <param name="Devices">组内的设备。</param>
/// <param name="Points">组内的点表。</param>
public sealed record GuideDeviceGroup(
    int UnitId,
    bool Writable,
    IReadOnlyList<GuideDevice> Devices,
    IReadOnlyList<GuidePoint> Points);

/// <summary>指南里的一台设备。</summary>
/// <param name="SerialNumber">序列号。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="Type">设备类型名。</param>
/// <param name="Manufacturer">厂商。</param>
/// <param name="Model">型号。</param>
public sealed record GuideDevice(
    string SerialNumber,
    string DisplayName,
    string Type,
    string Manufacturer,
    string Model);

/// <summary>指南里的一行点表。</summary>
/// <param name="ComponentId">场景内的组件 Id。</param>
/// <param name="TagName">点位名。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="Unit">工程单位。</param>
/// <param name="DataType">协议上的数据类型。</param>
/// <param name="Access">读写方向。</param>
/// <param name="Area">寄存器区。</param>
/// <param name="DisplayAddress">学生看到的地址，如 40001。</param>
/// <param name="StartAddress">协议里的 0 基地址。</param>
/// <param name="WordCount">占几个寄存器。</param>
/// <param name="Scale">换算系数。</param>
/// <param name="Offset">换算偏置。</param>
/// <param name="Writable">能否写入。</param>
/// <param name="UnitId">站号。</param>
public sealed record GuidePoint(
    string ComponentId,
    string TagName,
    string DisplayName,
    string Unit,
    string DataType,
    string Access,
    string Area,
    int DisplayAddress,
    int StartAddress,
    int WordCount,
    double Scale,
    double Offset,
    bool Writable,
    int UnitId);

/// <summary>预览一次 Modbus 读取的请求。</summary>
/// <param name="Area">寄存器区：holding 或 coil。</param>
/// <param name="StartAddress">起始地址（协议里的 0 基地址）。</param>
/// <param name="Quantity">数量。</param>
public sealed record ModbusPreviewRequest(string Area, int StartAddress, int Quantity);

/// <summary>预览里解码出来的一行。</summary>
/// <param name="ComponentId">组件 Id。</param>
/// <param name="TagName">点位名。</param>
/// <param name="DisplayAddress">该点位的显示地址。</param>
/// <param name="DataType">协议上的数据类型。</param>
/// <param name="Unit">工程单位。</param>
/// <param name="RawValue">原始值（未乘倍率）。</param>
/// <param name="Value">工程值。</param>
/// <param name="WordCount">占用的字数。</param>
/// <param name="ByteOrder">字节序。</param>
public sealed record ModbusPreviewValueDto(
    string ComponentId,
    string TagName,
    int DisplayAddress,
    string DataType,
    string Unit,
    double RawValue,
    double Value,
    int WordCount,
    string ByteOrder);

/// <summary>预览一次 Modbus 读取的响应。</summary>
/// <param name="Ok">这一帧能不能读到。</param>
/// <param name="Error">读不到时的原因。</param>
/// <param name="FunctionCode">功能码：03 读保持寄存器，01 读线圈。</param>
/// <param name="UnitId">站号。</param>
/// <param name="StartAddress">起始地址（0 基）。</param>
/// <param name="Quantity">数量。</param>
/// <param name="Tx">请求帧的十六进制（含 MBAP 头）。</param>
/// <param name="Rx">响应帧的十六进制（含 MBAP 头）。</param>
/// <param name="Words">读到的原始字。</param>
/// <param name="Values">解码出来的点位值。</param>
public sealed record ModbusPreviewDto(
    bool Ok,
    string? Error,
    int FunctionCode,
    int UnitId,
    int StartAddress,
    int Quantity,
    string Tx,
    string Rx,
    IReadOnlyList<int> Words,
    IReadOnlyList<ModbusPreviewValueDto> Values);

/// <summary>一台设备的 MQTT 主题与当前载荷样例。</summary>
/// <param name="ComponentId">组件 Id。</param>
/// <param name="GroupId">设备组（站号）。</param>
/// <param name="Writable">是否接受命令。</param>
/// <param name="TelemetryTopic">遥测主题。</param>
/// <param name="CommandTopic">命令主题。只写设备没有命令主题时为 null。</param>
/// <param name="StatusTopic">状态主题。</param>
/// <param name="Payload">遥测载荷样例。</param>
public sealed record MqttSampleDto(
    string ComponentId,
    int GroupId,
    bool Writable,
    string TelemetryTopic,
    string? CommandTopic,
    string StatusTopic,
    string Payload);

/// <summary>历史帧：某个仿真整秒时刻的全部点位值与质量。</summary>
/// <param name="T">采样时刻（仿真起点后的整秒数）。</param>
/// <param name="SimTime">该时刻的仿真时钟。</param>
/// <param name="Values">点位值，按「组件Id.点位名」索引。</param>
/// <param name="Qualities">点位质量（Good / Bad / Uncertain），与 <paramref name="Values"/> 同键。</param>
public sealed record HistoryFrameDto(
    double T,
    DateTimeOffset SimTime,
    IReadOnlyDictionary<string, double> Values,
    IReadOnlyDictionary<string, string> Qualities);

/// <summary>实例的点位历史：每仿真秒一帧，只保留最近一段。</summary>
/// <param name="RunId">实例 Id。</param>
/// <param name="State">实例状态（Running / Paused …）。</param>
/// <param name="CapacitySeconds">最多保留的秒数。</param>
/// <param name="StepSeconds">采样间隔（秒）：目前固定 1 秒一帧。</param>
/// <param name="Frames">保留的帧，按 <c>T</c> 升序；最早的一帧不一定是实例起点（超出窗口的已丢弃）。</param>
public sealed record RunHistoryDto(
    string RunId,
    string State,
    int CapacitySeconds,
    int StepSeconds,
    IReadOnlyList<HistoryFrameDto> Frames);
