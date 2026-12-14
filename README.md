# SimYard · 虚拟设备仿真平台

在中心服务器上仿真「被控对象」（传感器 + 执行器 + 工艺过程），学生用自己编写的上位机 / 控制器程序，经 **Modbus TCP** 与 **MQTT** 接入，完成数据采集、监控与闭环控制实训。

平台仿真的是被控对象，控制逻辑由学生的程序实现——学生的程序是控制器，平台是被控设备，与真实产线的结构一致。

## 项目状态

**v0.1 开发中，尚未发布。** 仿真内核（固定步长、双缓冲、确定性推进）、温室工艺模型、Modbus TCP 从站与 MQTT 协议层已经实现并通过测试；运行实例管理、Web 控制台尚未实现。

| 里程碑 | 内容 | 状态 |
| --- | --- | --- |
| M0 | 打通最窄链路：仿真内核 + 温室模型 + Modbus TCP 从站 | 基本完成（内核、模型、从站、命令行入口、pymodbus 与 NModbus4 互操作矩阵已完成；Modbus Poll 手测改为 Linux 等价方案，见 docs/07；与真实仪表的点表核对待做） |
| M1 | 多用户隔离 + MQTT + 运行实例管理 | 已完成（MQTT 协议层、运行实例管理、端口池与配额、归属校验、Cookie 认证与三角色、账号 CSV 导入、存储层、场景模板存储、Modbus 激活绑定 IP 含自动撤销、审计日志、设备断线重连、MQTT 3.1.1 兼容） |
| M2 | Web 控制台 | 未开始 |
| M3 | 可发布 v0.1：部署、文档、示例、CI | 未开始 |

## 文档

| 文档 | 内容 |
| --- | --- |
| [需求规格](docs/01-需求规格.md) | 定位、用户场景、领域模型、功能需求、首个场景设计、范围边界 |
| [架构设计](docs/02-架构设计.md) | 架构原则、系统结构、内核设计、协议适配、多用户隔离、接口契约、部署 |
| [MVP 计划](docs/03-MVP计划.md) | 里程碑与验收标准、不做清单、设备库路线图、贡献路径 |
| [Modbus 互操作测试报告](docs/05-互操作测试报告.md) | 第三方客户端（pymodbus、NModbus4）互操作结果与已修正的问题 |
| [MQTT 接入验证](docs/06-MQTT接入验证.md) | MQTT 协议层的自动化用例、端到端验证与尚未覆盖项 |
| [Modbus 手测与点表核对](docs/07-Modbus手测与点表核对.md) | 没有 Windows 时用什么替代 Modbus Poll，以及与真实仪表核对寄存器点表的清单 |
| [Web 控制台设计](docs/08-Web控制台设计.md) | M2 的界面设计：信息架构、逐页设计、可视化画布、实时通道、工作拆分 |

## 开发环境

- .NET 10 SDK（`global.json` 锁定 10.0.x 特性带）
- Node.js 22+（仅前端需要）

```bash
# 后端：编译与测试
dotnet build SimYard.slnx
dotnet test SimYard.slnx

# 前端
cd web && npm install && npm run dev   # 开发服务器在 5173，API 代理到 8080

# 互操作：用第三方客户端验证 Modbus 从站（脚本自行拉起从站）
pip install pymodbus
python tests/interop/python/interop_pymodbus.py
```

没有 Windows 时，用自带的浏览器脚本代替 Modbus Poll（持续轮询 + 随手写点）：

```bash
pip install pymodbus
python samples/python-pymodbus/modbus_browser.py --host 127.0.0.1 --port 1502
```

### 跑一个仿真实例

```bash
dotnet run --project src/SimYard.Host -- --console --port 1502 --mqtt-port 1883
```

启动后控制台会打印连接信息与寄存器表，用任意 Modbus 客户端连 `127.0.0.1:1502`（单元号 1）即可：

| 地址 | 点位 | 类型 | 换算 | 读写 |
| --- | --- | --- | --- | --- |
| 40001 | 温度 | int16 | ×0.1 | 读 |
| 40002 | 湿度 | uint16 | ×0.1 | 读 |
| 40003 | 风机转速给定 | uint16 | ×1 | 写 |
| 40004 | 风机实际转速 | uint16 | ×1 | 读 |
| 00001 | 风机启停 | bool | — | 写 |

密闭状态下室内持续升温；写 `00001` 启动风机后，风机 5 秒内升到全速，室内外温差超过 8℃ 后温度开始下降。

同一进程还会启动内置 MQTT Broker（默认 1883），控制台会打印用户名、密码与主题表。用 MQTTX 按这些凭据连接即可：

| 主题 | 方向 | 说明 |
| --- | --- | --- |
| `sim/console/{device}/telemetry` | 平台 → 学生 | 遥测，每秒一条，QoS 0 |
| `sim/console/{device}/command` | 学生 → 平台 | 命令，QoS 1，载荷 `{"tags":{"speedSetpoint":80}}` |
| `sim/console/{device}/status` | 平台 → 学生 | 在线状态，保留消息，掉线时 LWT 发 `{"online":false}` |

遥测载荷形如 `{"ts":"2026-12-14T08:00:00.000Z","tags":{"temperature":25.3,"humidity":60.1}}`，质量非 Good 时追加 `"quality"`。命令载荷的键可以是 `tagName`（本设备内）或 `component.tagName`（显式指定）。

## 仓库结构

```
src/
  SimYard.Core/                    仿真内核（纯类库，不依赖任何其他项目）
  SimYard.DeviceTypes/            内置设备类型与工艺模型
  SimYard.Protocols.Abstractions/ 协议适配抽象与绑定模型
  SimYard.Protocols.ModbusTcp/    Modbus TCP 从站
  SimYard.Protocols.Mqtt/         MQTT Broker 与设备客户端
  SimYard.Storage/                EF Core 存储：账号、场景模板、审计
  SimYard.Host.Contracts/         前后端共享的 DTO
  SimYard.Host/                   ASP.NET Core 宿主（API、SignalR、仿真调度）
tests/                            单元测试、互操作测试、集成测试
web/                              React + TypeScript 前端
samples/                          学生侧示例客户端
deploy/                           Dockerfile 与 docker-compose
docs/                             需求、架构、计划
```

## 运行实例 API

服务形态（不加 `--console`）提供运行实例的 REST 接口：

```bash
dotnet run --project src/SimYard.Host
```

```bash
# 登录（首次启动会自动创建管理员 admin，密码来自配置 Database:AdminPassword）
curl -c cookies.txt -X POST http://localhost:8080/api/auth/login \
  -H 'Content-Type: application/json' -d '{"userName":"admin","password":"admin123"}'

# 批量导入学生账号（CSV：用户名,显示名,初始密码,角色）
curl -b cookies.txt -X POST http://localhost:8080/api/admin/users/import \
  --data-binary $'s001,张三,stu123,student\ns002,李四,stu123,student'

# 教师下发自定义场景模板（教师或管理员身份）
curl -b cookies.txt -X POST http://localhost:8080/api/scene-templates \
  -H 'Content-Type: application/json' -d @scene-template.json

# 创建实例（sceneTemplateId 留空则用内置的温室模板）
curl -b cookies.txt -X POST http://localhost:8080/api/runs \
  -H 'Content-Type: application/json' -d '{"name":"一班温室"}'

# 查询自己的实例
curl -b cookies.txt http://localhost:8080/api/runs

# 取连接信息（Modbus 端口与 MQTT 凭据）
curl -b cookies.txt http://localhost:8080/api/runs/{id}/connection-info

# 激活 Modbus 连接：端口开始监听，并只接受来自你这个 IP 的连接
curl -b cookies.txt -X POST http://localhost:8080/api/runs/{id}/activate

# 撤销激活：端口停止监听
curl -b cookies.txt -X POST http://localhost:8080/api/runs/{id}/deactivate

# 审计记录（管理员）
curl -b cookies.txt http://localhost:8080/api/admin/audit
```

Modbus 端口在实例创建时就分配好了，但**默认不监听**：不激活的话，扫描端口池看不到任何东西。激活后从站只接受绑定 IP 的连接，名单外的连接会被直接断开。

身份用 Cookie 认证；访问他人实例返回 403，未登录返回 401。

### 配置项

| 配置项 | 默认值 | 说明 |
| --- | --- | --- |
| `Database:Provider` | `Sqlite` | `Sqlite` 或 `PostgreSql` |
| `ConnectionStrings:SimYard` | `Data Source=simyard.db` | 数据库连接串 |
| `Database:AdminPassword` | `admin123` | 首次启动创建的管理员密码，生产环境务必覆盖 |
| `Mqtt:Port` | `1883` | MQTT 端口，0 表示系统分配 |
| `Modbus:PortStart` / `Modbus:PortEnd` | `1502` / `1699` | Modbus 端口池范围 |
| `Modbus:ActivationTimeoutMinutes` | `120` | 激活后多久没有客户端连接就自动撤销 |

## 部署

目标平台是 Debian 12 及以上，两条路径：

```bash
# 方式一：Docker Compose（推荐）
cd deploy && cp .env.example .env && docker compose up -d

# 方式二：原生部署
dotnet publish src/SimYard.Host/SimYard.Host.csproj -c Release -o /opt/simyard
```

需开放的端口：8080（Web）、1883（MQTT）、1502–1699（Modbus 端口池）。

## 参与开发

见 [CONTRIBUTING.md](CONTRIBUTING.md)。加一个新设备类型只需要实现 `IComponent` 并写一份点位与寄存器绑定，不需要改动内核。

## 许可证

[Apache License 2.0](LICENSE)。贡献采用 DCO：每个提交信息末尾加一行 `Signed-off-by: 你的姓名 <你的邮箱>`。

## 致谢

面向高职院校的工业软件实训场景设计，感谢第一批愿意用真实学生做验证的教师。
