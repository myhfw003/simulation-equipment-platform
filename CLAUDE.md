# 虚拟设备仿真平台（SimYard）

## 需求
- 想做一个虚拟设备仿真（各种传感器等）的平台，主要用于教学和培训
- 初期先支持Modbus 和MQTT协议，后续MVP跑通，会将协议扩展开来
- 初期先做虚拟设备，后续再做Web UI用于管理设备等，后续考虑使用Unity来做设备、场景的可视化仿真和模拟
- 产品级，不仅仅是一个学习玩具，或者一次性的尝试，需要长远规划

## 已确认的关键决策
- 项目名 **SimYard**，Apache-2.0 许可证，贡献采用 DCO
- 定位：平台仿真「被控对象」（传感器 + 执行器 + 工艺过程），学生的程序是控制器，经 Modbus TCP / MQTT 接入
- 首个场景：温室环境监控；中心服务器多人在线；开源项目
- 目标平台 Debian 12 + Docker Compose 或原生部署；PostgreSQL 与 SQLite 双支持
- 单人开发，每周约 10 小时；v0.1 计划 16 周，里程碑见 docs/03

## 技术栈
- 后端 net10（.NET 10 LTS），ASP.NET Core + SignalR
- 仿真内核为纯类库（SimYard.Core），不依赖 ASP.NET / 数据库
- Modbus TCP 自研最小从站；MQTT 用 MQTTnet（内置 Broker）
- 前端 React + TypeScript + Vite（Ant Design + ECharts 待最终确认）

## 文档（改动前先读）
- `docs/01-需求规格.md` 功能需求、首个场景、范围边界
- `docs/02-架构设计.md` 内核设计、协议适配、多用户隔离、接口契约
- `docs/03-MVP计划.md` 里程碑、验收标准、不做清单、贡献路径

## 开发约定
- `dotnet build SimYard.slnx` / `dotnet test SimYard.slnx`；前端在 `web/` 下 `npm run build`
- 跑一个仿真实例：`dotnet run --project src/SimYard.Host -- --console --port 1502 --mqtt-port 1883`
- 提交信息用 conventional 格式，末尾带 DCO 的 `Signed-off-by`
- 改动仿真内核（SimYard.Core）必须保持确定性并补单元测试
- 仓库分层：Core（内核，不引用其他项目）→ DeviceTypes（设备）→ Scenes（场景模板）→ Protocols（协议）→ Storage（EF Core 存储）→ Host（宿主）
