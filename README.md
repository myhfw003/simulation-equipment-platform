# SimYard · 虚拟设备仿真平台

在中心服务器上仿真「被控对象」（传感器 + 执行器 + 工艺过程），学生用自己编写的上位机 / 控制器程序，经 **Modbus TCP** 与 **MQTT** 接入，完成数据采集、监控与闭环控制实训。

平台仿真的是被控对象，控制逻辑由学生的程序实现——学生的程序是控制器，平台是被控设备，与真实产线的结构一致。

## 项目状态

**v0.1.0-rc.1 预发布（公测候选），未正式发布。** 想在本机看温室数据，先[跑一个仿真实例](#跑一个仿真实例)；需要账号、模板和多人实例时，再启动[服务端 API](#运行实例-api)。两种模式默认都用 MQTT 1883，不要同时启动。

| 里程碑 | 内容 | 状态 |
| --- | --- | --- |
| M0 | 仿真内核、温室、Modbus TCP | 已有控制台和自动化测试。仿真步进不等于客户端连续轮询 10 分钟；真实仪表手册核对、Windows Modbus Poll 手测仍待做 |
| M1 | 多用户、MQTT、实例管理 | 部分实现。已有账号、实例创建和停止、端口池、激活与超时管理。跨机隔离和 MQTTX P99 待验 |
| M2 | 场景与实例 | **主线已改为场景**：场景是「过程底座 + 若干种设备，各有不同数量」，展开成实例即可连接。有场景库、实例页、连接指南、点表、时钟控制、故障注入、共享实例参与者、账号与审计页。课次、课堂总览与画布式模板按新定位已摘除（见下「版本与发布流程」） |
| M3 | 发布与运维 | 已有构建、CI、部署文件与版本发布流程（tag + CHANGELOG + 两站 Release + 镜像 tag 变量）。干净 Debian 部署、整班负载、长稳及备份恢复仍待验；多节点为实验性能力，未两机验收 |

[原 MVP 验收矩阵](docs/03-MVP计划.md)保留早期里程碑（课次等已摘除项在表中划线标注）。首课按 [首课实训](docs/10-首课实训.md) 的场景路径另验；历史协议报告不代表当前版本完整复验。

## 上手路径

用[服务模式](#本机启动)和 Web 工作台：在「场景」页建一个场景（选几种设备、各要几台），
点「开一个实例」，再从实例页取连接地址、站号与点表，用自己的程序接 MQTT 和 Modbus TCP。
场景模型见[场景模型](docs/14-场景模型.md)。

[千点回环验收](docs/11-温室采集验收.md#一次本机实测)用一个 Modbus TCP 网关和 1000 个 MQTT 设备会话核对同一组逻辑点。这不是 1000 个独立 Modbus 站或整班容量承诺。

## 文档

| 文档 | 内容 |
| --- | --- |
| [需求规格](docs/01-需求规格.md) | 定位、用户场景、领域模型、功能需求、首个场景设计、范围边界 |
| [架构设计](docs/02-架构设计.md) | 架构原则、系统结构、内核设计、协议适配、多用户隔离、接口契约、部署 |
| [MVP 计划](docs/03-MVP计划.md) | 里程碑与验收标准、不做清单、设备库路线图、贡献路径 |
| [Modbus 互操作测试报告](docs/05-互操作测试报告.md) | 第三方客户端（pymodbus、NModbus4）互操作结果与已修正的问题 |
| [MQTT 接入验证](docs/06-MQTT接入验证.md) | MQTT 协议层的自动化用例、端到端验证与尚未覆盖项 |
| [Modbus 手测与点表核对](docs/07-Modbus手测与点表核对.md) | 没有 Windows 时用什么替代 Modbus Poll，以及与真实仪表核对寄存器点表的清单 |
| [Web 控制台设计](docs/08-Web控制台设计.md) | 早期界面方案：信息架构、可视化画布与实时通道，不是当前操作手册 |
| [课堂实验重设计提案](docs/09-课堂实验重设计提案.md) | 版本化点表、教学接入与容量验证方向（历史提案） |
| [首课实训](docs/10-首课实训.md) | 建 A/B 两个场景、学生展开实例、接线辨认探头、验收步骤（2026-12-21 按场景主线改写） |
| [设备扩展与多点采集验收](docs/11-温室采集验收.md) | 场景里换设备、注册新模型、带质量点与剧本故障的升温场景、复跑百点和千点回环 |
| [场景模型](docs/14-场景模型.md) | 平台主线：场景、设备清单、展开流程、地址与站号规则 |
| [备份与恢复](docs/16-备份与恢复.md) | SQLite / PostgreSQL 备份命令、场景模板导出与导回、不备清单 |
| [连接与点表](docs/17-连接与点表.md) | 从场景到实例的连接步骤、Modbus 地址与换算、MQTT 主题与报文、点表排法 |
| [部署说明](docs/18-部署说明.md) | Docker Compose 与原生 + systemd 两条路径、配置项、防火墙、升级回滚、常见问题 |
| [变更记录](CHANGELOG.md) | 各版本的新增、变更、修正与已知问题 |
| [设备行为说明](docs/19-设备行为说明.md) | 温室内各设备的点位、执行器爬升、传感器采样与质量戳、故障注入效果与时间尺度 |
| [规模与并发设计](docs/20-规模与并发设计.md) | 单节点 1000 个并发实例的目标、现状瓶颈、网关端口 + 站号、统一调度器、多节点方案（草案） |

## 开发环境

以下命令从仓库根目录执行。默认使用 Bash；登录示例使用 PowerShell。

- 后端：.NET 10 SDK（`global.json` 从 10.0.100 起允许同一 10.0 系列的更新特性带）。
- 前端：Node.js 22 和 npm。开发服务器在 5173，**监听所有网卡**（局域网内的浏览器可直接访问），代理 `/healthz`、`/api`、`/hubs` 到本机 8080，不会自动启动服务端。
- 互操作：Python 3.12；pymodbus 与 mbpoll 按需安装。仅使用隔离的本机开发环境，先确认没有指向真实设备或共享数据库的配置。

```bash
dotnet build SimYard.slnx -c Release
dotnet test SimYard.slnx -c Release --no-build
(cd web && npm ci && npm run build)
# 开发工作台需同时启动服务端，另开终端：cd web && npm run dev
```

[互操作脚本](tests/interop/README.md)会自行构建和启动仓内 Host，在回环动态端口上读写仿真点位；无需手动开从站。先还原依赖，移除旧的 `SIMYARD_PORT`、`SIMYARD_PROJECT` 环境变量。就绪超时可用 `SIMYARD_TIMEOUT` 设置（秒，默认 90，范围 1–600）。

```bash
dotnet restore src/SimYard.Host/SimYard.Host.csproj
python -m unittest discover -s tests/interop/python  # 仅检查测试入口
python -m pip install pymodbus==3.16.3
python tests/interop/python/interop_pymodbus.py
bash tests/interop/shell/interop_mbpoll.sh          # Linux，另需 mbpoll
```

手动观察请先启动下方控制台，再按[手测说明](docs/07-Modbus手测与点表核对.md)连接。寄存器浏览器会连接指定端口，与上述自动脚本不同。

### 跑一个仿真实例

控制台只启动单个仿真和两个回环协议端口，不启用 Web、账号或数据库。输出含本次 MQTT 凭据，请勿转发。按 Ctrl+C 停止。

```bash
dotnet run --project src/SimYard.Host --no-launch-profile -- --console --port 1502 --mqtt-port 1883
```

确认启动成功，再用 Modbus 客户端连接控制台给出的地址（本例为 `127.0.0.1:1502`，单元号 1）。默认模板使用以下点表；采用零基地址的客户端用功能码 03 从 0 读 7 个保持寄存器（40001–40007，光照占 40005 与 40006 两个）。

| 地址 | 点位 | 类型 | 换算 | 读写 |
| --- | --- | --- | --- | --- |
| 40001 | 温度 | int16 | ×0.1 | 读 |
| 40002 | 湿度 | uint16 | ×0.1 | 读 |
| 40003 | 风机转速给定 | uint16 | ×1 | 写 |
| 40004 | 风机实际转速 | uint16 | ×1 | 读 |
| 40005–40006 | 光照 | uint32 | ×1 | 读 |
| 40007 | 二氧化碳浓度 | uint16 | ×1 | 读 |
| 00001 | 风机启停 | bool | — | 写 |

首次有效采样前温湿度质量为 `Uncertain`，Modbus 点表不含质量位。默认风机给定 100%，先等室内比室外高至少 8℃（约 6 分钟），再写 `00001` 启动。观察 `40004` 在约 5 秒内升至 100，再比较开机前后均温。过早开机时室温仍可能上升。

内置 MQTT Broker 默认监听 `127.0.0.1:1883`。使用本次控制台凭据，`{device}` 替换为组件 ID（如 `th`、`fan`）：

| 主题 | 方向 | 说明 |
| --- | --- | --- |
| `sim/console/{device}/telemetry` | 平台 → 学生 | 周期 1 秒，变化可额外触发，QoS 0 |
| `sim/console/{device}/command` | 学生 → 平台 | QoS 1；风机示例 `{"tags":{"run":1,"speedSetpoint":80}}` |
| `sim/console/{device}/status` | 平台 → 学生 | 保留在线状态，异常断开由遗嘱消息（LWT）通知离线 |

遥测示例：`{"ts":"2026-12-14T08:00:00.000Z","tags":{"temperature":25.3,"humidity":60.1}}`。质量非 Good 时追加 `quality`。命令使用工程量，键限当前设备的点位名或同设备的 `组件ID.点位名`。没有业务回执，请核对后续遥测中的实际值。

## 仓库结构

```
src/
  SimYard.Core/                    仿真内核（纯类库，不依赖任何其他项目）
  SimYard.DeviceTypes/            内置设备类型与工艺模型
  SimYard.Scenes/                  场景模板、校验与构建器
  SimYard.Protocols.Abstractions/ 协议适配抽象与绑定模型
  SimYard.Protocols.ModbusTcp/    Modbus TCP 从站
  SimYard.Protocols.Mqtt/         MQTT Broker 与设备客户端
  SimYard.Storage/                EF Core 存储：账号、场景模板、审计
  SimYard.Host.Contracts/         前后端共享的 DTO
  SimYard.Host/                   ASP.NET Core 宿主（API、SignalR、仿真调度）
tests/                            单元测试、互操作测试、集成测试
web/                              React + TypeScript 前端
samples/                          学生侧示例客户端
scripts/                          仓库维护脚本（依赖许可证检查、PostgreSQL 冒烟、本机负载冒烟）
deploy/                           Dockerfile 与 docker-compose
docs/                             需求、架构、计划
```

依赖许可证检查（CI 的 `licenses` 作业也跑这一条）：

```bash
dotnet restore SimYard.slnx
python3 scripts/check_licenses.py
```

脚本读各项目的 `obj/project.assets.json` 与 NuGet 缓存里的 `.nuspec`，以及 `web/package-lock.json`，逐包列出许可证并对照允许清单（MIT / ISC / BSD / Apache-2.0 / PostgreSQL 等）。新增依赖后先跑它，不在清单里的会在 CI 失败。

## 运行实例 API

服务启动时会执行数据库迁移。先停掉控制台，确认使用独立测试库、没有遗留的公网监听配置。已有库先备份；只想体验单实例时无需启动这里的服务。

### 本机启动

所有环境在账号表为空时都必须显式提供非空白的初始管理员口令。以下示例使用独立的临时 SQLite 目录；记录目录便于复用，重做 `mktemp` 会创建另一套空库。请勿开启命令跟踪或把口令写进命令行。

```bash
(
  set -e
  umask 077
  dbdir=$(mktemp -d)
  printf '测试库目录：%s\n' "$dbdir"
  export Database__Provider=Sqlite ConnectionStrings__SimYard="Data Source=$dbdir/simyard.db"
  read -rsp '初始管理员口令：' Database__AdminPassword
  printf '\n'
  export Database__AdminPassword
  dotnet run --project src/SimYard.Host --no-launch-profile -- --urls http://127.0.0.1:8080
)
```

首个账号是 `admin`。账号已存在时，改变初始化配置不会重置密码。复用同一数据库时，原生进程无需再提供初始化口令；Compose 的变量要求见下文。用本机另一终端检查：

```bash
curl -fsS http://127.0.0.1:8080/healthz
```

预期为 `{"status":"ok"}`。这只检查 HTTP 服务；没有 `wwwroot/index.html` 时访问根路径不会显示页面。

### 登录与创建

下面用 PowerShell 在本机测试，口令交互输入，Cookie 只保留在会话中。在同一窗口执行，避免把连接详情或会话对象写入日志。

```powershell
$base = 'http://127.0.0.1:8080/api'
$login = Get-Credential -UserName admin -Message '输入本机测试账号的口令'
$body = @{ userName = $login.UserName; password = $login.GetNetworkCredential().Password } | ConvertTo-Json
try {
  Invoke-RestMethod "$base/auth/login" -Method Post -SessionVariable session -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($body))
} finally {
  $body = $null
  $login = $null
}
$sceneBody = @{ name = 'demo'; devices = @(@{ type = 'TempHumiditySensor'; count = 1 }, @{ type = 'Fan'; count = 1 }) } | ConvertTo-Json -Depth 4
$scene = Invoke-RestMethod "$base/scenes" -Method Post -WebSession $session -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($sceneBody))
$instance = Invoke-RestMethod "$base/scenes/$($scene.id)/instances" -Method Post -WebSession $session -ContentType 'application/json' -Body '{"mode":"Independent"}'
$uri = "$base/runs/$($instance.runId)"
Invoke-RestMethod "$uri/activate" -Method Post -WebSession $session
$info = Invoke-RestMethod "$uri/connection-info" -WebSession $session
$info | Select-Object host, port, unitId, mqttHost, mqttPort, mqttTopicPrefix
# 若未显示端口或连接信息，请勿尝试写点。体验结束后在同一窗口执行：
# Invoke-RestMethod "$uri/stop" -Method Post -WebSession $session
# Invoke-RestMethod "$base/auth/logout" -Method Post -WebSession $session
```

- **实例只归创建人（及共享参与者）。** 学生只看到并操作自己的实例与参与的共享实例；教师和管理员可只读查看学生实例的快照、历史与故障真值，并可为任何实例注入故障，但拿不到他人凭据与接线单，也不能写入、激活或停掉他人实例。未登录返回 401；他人实例通常返回 403，停止他人实例与不存在的实例都返回 404。所有环境使用登录 Cookie，共享实例可凭邀请码加入（`POST /api/scene-instances/join`）。
- **激活与停止不同。** 展开时在共享网关端口上预留一个站号（多实例可共用同一个端口的不同站号，见 `GET /api/cluster/node` 的容量），但不监听所列端口。所有者应从与控制程序同一来源 IP 的机器激活，或在实例页签发连接令牌给对方机器在 `/connect` 兑换，或开启「同网段放行」。撤销只关 Modbus，有空闲超时（`Modbus:ActivationTimeoutMinutes`）；停止才释放实例资源。服务正常重启后，从场景展开的实例按 `RunDeclarations` 声明自动重建（新 `runId`，仿真从起点重跑，历史不恢复）；主动停止、到期或场景已删的实例不再恢复。
- **连接信息只给本人（及共享参与者）。** MQTT 使用实例专属凭据及主题前缀 `sim/{runId}`，凭据不能转发。服务实例的主题是 `sim/{runId}/g{站号}/{设备}/telemetry`，与控制台模式的 `sim/console/...` 不同，以连接信息与接线单为准。点表取 `GET /api/runs/{runId}/wiring`（JSON，或加 `?format=csv`），不含凭据。

| 操作 | 请求与限制 |
| --- | --- |
| 本人改密 | `POST /api/auth/change-password`，JSON 字段 `currentPassword`、`newPassword`。新口令至少 12 个字符且不同于原口令。成功 204 后重新登录；旧会话在后续请求时失效 |
| 批量导入 | `POST /api/admin/users/import`，请求体为 UTF-8 CSV，可选表头 `用户名,显示名,初始密码,角色`。每行四列，用户名和显示名各最多 64 字符，口令非空白。教师只可导入 Student；管理员还可导入 Teacher、Admin。核对 `created`、`skipped`、`failed`，HTTP 200 不代表每行成功 |
| 新建 / 修改场景 | 任何已登录账号 `POST /api/scenes` 或 `PUT /api/scenes/{id}`（只有作者能改），请求体见 [场景模型](docs/14-场景模型.md) 与[首课实训](docs/10-首课实训.md) 的示例；公开场景进场景库，所有人可展开，勿写入敏感信息 |
| 展开实例 | `POST /api/scenes/{id}/instances`，请求体可选 `{ name, mode, count }`（`mode` 为 `Independent` 或 `Shared`；`count` 批量 ≤ 50）。场景校验失败返回 400，配额或容量耗尽返回 409；旧的 `POST /api/runs` 与 `SceneTemplates` 已于 2026-12-18 摘除 |
| 查询与撤销 | `GET /api/runs` 列出本人实例；`POST /api/runs/{id}/deactivate` 撤销激活 |
| 审计 | 管理员 `GET /api/admin/audit`，可按 `action`（前缀）、`actor`、`from`、`to` 过滤，用 `limit` 与 `offset` 分页；返回 `{ items, total, limit, offset }`。管理操作日志不等于协议逐条读写日志 |
| 场景导出 | 管理员 `GET /api/scenes/export`，导出全部场景（含私有）模板；命令见[备份与恢复](docs/16-备份与恢复.md) |
| 账号处置 | 管理员 `POST /api/admin/users/{userName}/disable` 与 `/enable` 停用与启用账号（不能停用自己），`POST /api/admin/users/{userName}/reset-password` 重置口令，请求体 `{"newPassword": "至少 12 位"}`。停用与改密都会让旧会话在下一次请求时失效 |

### 服务配置

环境变量用双下划线代替冒号，例如 `Runs__MaxPerUser`。以下是服务模式默认值，不用于控制台。

| 配置项 | 默认值与用途 |
| --- | --- |
| `ASPNETCORE_URLS` 或 `--urls` | 未指定时 `http://127.0.0.1:8080` |
| `Database:Provider`、`ConnectionStrings:SimYard` | `Sqlite`、`Data Source=simyard.db`；改用 `PostgreSql` 时配套提供连接串 |
| `Database:AdminPassword` | 无默认口令；空库首次启动必填 |
| `Modbus:BindAddress`、`Mqtt:BindAddress` | 各自监听的本机 IPv4，默认 `127.0.0.1` |
| `SimYard:PublicHost` | 返回给学生的主机名或 IPv4，默认 `127.0.0.1`；`Modbus:PublicHost`、`Mqtt:PublicHost` 可分别覆盖，不填协议和端口 |
| `Mqtt:Port` | 1883；0 由系统分配 |
| `Mqtt:Transport` | 默认 `ClientSingle`（每个实例一条 MQTT 客户端连接）；可选 `ClientPerDevice`（每台设备一条）与 `ServerInject`（设备不建客户端连接，由 Broker 直接注入，规模实验用） |
| `Security:LoginMaxAttempts`、`Security:LoginWindowSeconds`、`Security:LoginLockoutSeconds` | 5、300、60。登录失败次数达到阈值即锁定该「账号 + 来源 IP」与该来源 IP，锁定期内直接返回 429；登录成功即清零。阈值设为 0 表示不启用限流 |
| `Modbus:PortStart`、`Modbus:PortEnd` | 1502–1699，含两端 |
| `Modbus:ActivationTimeoutMinutes` | 120。未接入时从激活开始，接入过则从最后一个已准入连接断开开始 |
| `Modbus:TrustedCidrs` | 空。追加受信任网段（逗号分隔的 CIDR，如 `172.16.90.0/24`）。另自动信任 `Modbus:PublicHost` 所在的 /24。实例开启「同网段放行」后，这些网段里的机器可直接连 Modbus |
| `Runs:MaxPerUser`、`Runs:MaxTotal`、`Runs:MaxDurationMinutes`、`Runs:StaffMaxDurationMinutes` | 每人 20 个、单节点总共 1000 个、学生创建起 240 分钟到期停止，教师与管理员默认不限时长；0 表示不限；与端口空闲无关。单个账号可在账号管理页或 `POST /api/admin/users/{userName}/run-quota` 单独设定上限 |
| `Cluster:NodeId`、`Cluster:PublicUrl`、`Cluster:Peers`、`Cluster:SharedSecret` | 0（单节点，实例 Id 形如 `run-xxxxxxxx`）、空串、空、空。**多节点为实验性能力，尚未两机验收**：每节点设不同 NodeId（>0，实例 Id 变为 `run-n{NodeId}-xxxxxxxx`）、PublicUrl 写该节点对外 API 地址、Peers 写其它节点（如 `2=http://10.0.0.12:8080`）、SharedSecret 各节点一致；`GET /api/cluster/node` 可核对；Nginx 路由示例见 `deploy/nginx/simyard-multi-node.conf` 与 docs/18 §3.7。已知限制：跨节点创建与跨节点 Cookie 会话不可用，批量接口与令牌兑换不跨节点；v0.1 只承诺单节点 |
| `Runs:HistorySeconds`、`Runs:HistoryBudgetMB` | 每实例点位历史保留 1800 秒、全部实例历史总预算 512 MB（超出按最久未访问优先缩短，下限 60 秒）；批量创建的实例默认保留 300 秒 |
| 批量与分页 | `POST /api/scenes/{id}/instances` 加 `count`（≤50）；`POST /api/runs/batch/activate`、`/api/runs/batch/stop`、`/api/runs/batch/connection-info`（JSON/CSV）；`GET /api/runs?skip=&take=&status=&sceneId=` 返回 `{items,total,skip,take}`，不带分页参数保持数组格式 |
| `Demo:Enabled` | 空（关）。设为 `true` 时启动会创建 `stu_demo` / `tch_demo` / `adm_demo` 三个演示账号（口令 `Demo@SimYard-2026`），登录页显示并支持点击直接登录；正式上线保持关闭 |
| `Web:TrustedProxyAddresses` | 空。登记可信反向代理的 IP（逗号分隔），服务端据此还原真实来源 IP；默认只信回环 |
| `Modbus:ActivationCheckSeconds` | 30。空闲撤销和实例到期共用检查周期，不保证精确到秒 |

## 部署

目标 Debian 12 及以上。下面是部署步骤，尚非干净机器验收报告；更完整的路径（含 systemd 单元、配置项、防火墙、升级回滚）见[部署说明](docs/18-部署说明.md)。HTTP、Modbus、MQTT 示例只用于受控网络，不要直接暴露到公网。共享出口、反向代理或容器转发可能改变服务端看到的来源 IP；若不能区分学生，不能把 IP 限制当作人员隔离。

**Docker Compose**：在 `deploy/` 中仅首次从 `.env.example` 创建私有 `.env`，分别填写强随机的 `POSTGRES_PASSWORD` 和 `ADMIN_PASSWORD`。两项在 Compose 配置解析时均必填，勿提交该文件。确认目标数据卷后执行：

```bash
(cd deploy && docker compose up -d --build && docker compose ps)
```

容器内监听所有接口，宿主机映射默认只限回环。向实训局域网提供服务时，同时设置 `SIMYARD_BIND_IP` 为宿主机具体局域网 IPv4、`SIMYARD_PUBLIC_HOST` 为学生可达的主机名或 IPv4。只向授权网段开放 8080、1883 和所配端口池；修改端口时同步修改映射。更改初始化变量不会轮换已有账号。

**原生试运行**：需 .NET 10 SDK、ASP.NET Core 10 运行时和 Node.js 22。先通过受保护的运行环境提供上表中的测试库配置和首次口令。用新的输出目录构建前端、发布后端并启动：

```bash
(
  set -e
  out=$(mktemp -d)
  (cd web && npm ci && npm run build)
  dotnet publish src/SimYard.Host/SimYard.Host.csproj -c Release -o "$out"
  mkdir -p "$out/wwwroot"
  cp -R web/dist/. "$out/wwwroot/"
  cd "$out"
  dotnet SimYard.Host.dll
)
```

原生跨机访问需显式设置 Web、两个协议的监听地址和学生可达的 `PublicHost`。上线前还要落实持久目录、服务托管、访问控制、传输保护和备份。分别检查 `/healthz`、首页和静态资源、学生机取得的地址及协议连接，再按[首课验收单](docs/10-首课实训.md#教师与维护者验收单)以场景路径验证建场景、展开、接入到停止的全过程。

### 局域网内让学生机连上来

开发服务器（`npm run dev`）默认监听所有网卡，局域网内的浏览器直接打开它给出的地址即可。
两条路都走得通：

| 方式 | 浏览器访问 | 学生程序接 Modbus |
| --- | --- | --- |
| 开发服务器（`npm run dev`） | 可用 | 可用 |
| 发布版（`dotnet publish` + `cp -R web/dist/. "$out/wwwroot/"`） | 可用 | 可用 |

开发服务器这条路要额外做两件事，否则学生机只能看网页、连不上采集：

```bash
export Modbus__BindAddress=0.0.0.0 Mqtt__BindAddress=0.0.0.0
export SimYard__PublicHost=172.16.90.247   # 学生机可达的地址
```

- `Modbus:BindAddress` / `Mqtt:BindAddress` 默认 `127.0.0.1`，不改就只有本机能连。
- `SimYard:PublicHost` 是**返回给学生**的地址，不是监听地址。学生机拿到的是它能连上的那个 IP。

发布版方式则还要放开 Web 监听：`export ASPNETCORE_URLS="http://0.0.0.0:8080"`。

**为什么开发服务器需要特别处理**：Vite 把 `/api` 代理到 `127.0.0.1:8080`，服务端看到的来源地址是回环，
激活时绑定的准入 IP 也就成了回环——而 Modbus 从站只放行激活时记录的源 IP，
学生机自己的程序连过来会被拒（TCP 连得上，一个字节也不回）。
Vite 代理已配置 `xfwd` 带上真实客户端 IP，服务端也只对**可信代理**（默认回环）还原来源 IP，
两边配合，准入 IP 才绑得住学生机。直连服务时不认转发头，客户端自己塞的 `X-Forwarded-For` 不算数。

反向代理部署时，把代理地址登记进 `Web:TrustedProxyAddresses`（逗号分隔的 IP），否则真实来源 IP 认不出来。

### 学生机怎么被放行

Modbus 从站只放行「准入名单」里的来源地址。名单有三条来源：

| 通道 | 谁来开 | 怎么用 |
| --- | --- | --- |
| 激活绑定 | 归属者或参与者在自己的机器上点「激活」 | 绑的是激活者的来源 IP；同一台机器之后直接连 |
| 同网段放行 | 实例页勾选「同网段放行」 | 受信任网段里的机器直接连，不用任何凭证 |
| 连接令牌 | 实例页签发令牌并交给要接入的人 | 对方在**将来运行程序的那台机器**上打开 `/connect` 填令牌，服务端把该机的来源 IP 记进名单；之后用标准 Modbus 工具连 |

令牌只显示一次，服务端只留哈希。它不随 Modbus 报文走（协议里没有放它的位置），
而是用来「换准入」——换来的是那台机器的来源地址，不是一次性通行证。
作废令牌不影响已经换到准入的机器。

受信任网段的范围由部署方定：`Modbus:TrustedCidrs` 里显式写的那些，
加上按 `Modbus:PublicHost` 自动推出来的 /24（写成主机名时给不出网段，就只有前者）。
**实例自己决定开不开**：默认不开，否则同机房的学生能连上彼此的设备。

## 参与开发

见 [CONTRIBUTING.md](CONTRIBUTING.md)。温室是示例，不限定设备种类。已有设备可用模板组合；新行为需实现 `IComponent` 并在宿主使用的场景构建器中注册工厂，详见[设备扩展](docs/11-温室采集验收.md#从已有点位到新设备)。

## 许可证

[Apache License 2.0](LICENSE)。贡献采用 DCO：每个提交信息末尾加一行 `Signed-off-by: 你的姓名 <你的邮箱>`。

## 致谢

面向高职院校的工业软件实训场景设计，感谢第一批愿意用真实学生做验证的教师。
