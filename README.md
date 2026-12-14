# SimYard · 虚拟设备仿真平台

在中心服务器上仿真「被控对象」（传感器 + 执行器 + 工艺过程），学生用自己编写的上位机 / 控制器程序，经 **Modbus TCP** 与 **MQTT** 接入，完成数据采集、监控与闭环控制实训。

平台仿真的是被控对象，控制逻辑由学生的程序实现——学生的程序是控制器，平台是被控设备，与真实产线的结构一致。

## 项目状态

**v0.1 开发中，尚未发布。** 当前仓库是骨架：仿真内核（固定步长、双缓冲、确定性推进）与协议抽象层已经可以编译和测试，Modbus 从站、MQTT 适配器、Web 控制台尚未实现。

| 里程碑 | 内容 | 状态 |
| --- | --- | --- |
| M0 | 打通最窄链路：温湿度传感器 + 风机 + Modbus TCP 从站 | 进行中 |
| M1 | 多用户隔离 + MQTT + 运行实例管理 | 未开始 |
| M2 | Web 控制台 | 未开始 |
| M3 | 可发布 v0.1：部署、文档、示例、CI | 未开始 |

## 文档

| 文档 | 内容 |
| --- | --- |
| [需求规格](docs/01-需求规格.md) | 定位、用户场景、领域模型、功能需求、首个场景设计、范围边界 |
| [架构设计](docs/02-架构设计.md) | 架构原则、系统结构、内核设计、协议适配、多用户隔离、接口契约、部署 |
| [MVP 计划](docs/03-MVP计划.md) | 里程碑与验收标准、不做清单、设备库路线图、贡献路径 |

## 开发环境

- .NET 10 SDK（`global.json` 锁定 10.0.x 特性带）
- Node.js 22+（仅前端需要）

```bash
# 后端：编译与测试
dotnet build SimYard.slnx
dotnet test SimYard.slnx

# 前端
cd web && npm install && npm run dev   # 开发服务器在 5173，API 代理到 8080
```

## 仓库结构

```
src/
  SimYard.Core/                    仿真内核（纯类库，不依赖任何其他项目）
  SimYard.DeviceTypes/            内置设备类型与工艺模型
  SimYard.Protocols.Abstractions/ 协议适配抽象与绑定模型
  SimYard.Protocols.ModbusTcp/    Modbus TCP 从站
  SimYard.Protocols.Mqtt/         MQTT Broker 与设备客户端
  SimYard.Host.Contracts/         前后端共享的 DTO
  SimYard.Host/                   ASP.NET Core 宿主（API、SignalR、仿真调度）
tests/                            单元测试、互操作测试、集成测试
web/                              React + TypeScript 前端
samples/                          学生侧示例客户端
deploy/                           Dockerfile 与 docker-compose
docs/                             需求、架构、计划
```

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
