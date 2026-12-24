# 变更记录

本项目从 `0.1.0-rc.1` 开始按 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/) 记录变更，版本号遵循 [语义化版本](https://semver.org/lang/zh-CN/)。

发布流程、标签命名与两站同步步骤见 [CONTRIBUTING.md](CONTRIBUTING.md)「发布流程」。版本号只在两处维护：`Directory.Build.props` 的 `<Version>` 与本文件最新的版本标题；标签、CHANGELOG 标题、Docker 镜像 tag 必须一致。

## [未发布]

无。

## [0.1.0-rc.1] - 2026-12-22

首个公开预发布版本（公测候选）。定位：单节点、局域网教学与培训使用的虚拟设备仿真平台；首个场景为温室环境监控，支持 Modbus TCP 与 MQTT 两种协议接入。

### 新增

- 仿真内核（`SimYard.Core`）：固定步长确定性推进、双缓冲步进、点位模型与量程换算、质量戳（Good / Bad / Uncertain）、统一故障模型（离线 / 卡滞 / 漂移 / 噪声）。
- 温室设备套件：过程底座 `GreenhouseProcess`；温湿度变送器、温度探头、光照、二氧化碳传感器、加热器；风机、遮阳帘、喷淋阀、补光灯。
- 场景模型：场景 = 过程底座 + 设备清单（种类 × 数量、逐台参数与显示名、来源为现场生成或取自库存）+ 室外条件 + 剧本故障；展开成实例后可连接。共享实例支持邀请码加入，参与者与创建者同权。
- Modbus TCP 自研从站：功能码 01 / 02 / 03 / 04 / 05 / 06 / 0F / 10，异常码 01 / 02 / 03，共享网关端口 + 站号（1–247），未获准站号静默不响应。
- 内置 MQTT Broker：每实例独立凭据与主题前缀 `sim/{runId}`，Topic ACL、遗嘱在线状态、命令主题，默认每实例一条设备侧连接，可选 `ServerInject`。
- 多用户：管理员 / 教师 / 学生三种角色，CSV 批量导入账号，资源配额（每人 20、单节点 1000、学生 240 分钟到期，均可配置，0 = 不限），单账号配额覆盖。
- 访问准入：激活绑定来源 IP、同网段放行（受信任网段）、连接令牌（只在服务端存哈希，`/connect` 页面兑换）；实例级写开关与只读工位。
- 运行管理：端口 / 站号分配、空闲撤销、到期停止、批量展开（≤ 50）、批量激活 / 停止 / 导出连接信息、实例列表分页与筛选、声明式重启恢复。
- 可观测：`/healthz`、`/api/admin/metrics`（步数、每步耗时与 tick 抖动直方图、历史占用）、审计日志（管理操作与关键运行操作）。
- Web 控制台（React 19 + TypeScript + Vite）：工作台、场景库与场景编辑、实例页（连接信息、点表、趋势曲线、状态重放与 CSV 导出、故障注入、时钟控制、协议调试）、设备目录、设备库、我的设备、账号管理、审计日志、接入页 `/connect`。
- 两种持久化：SQLite（默认）与 PostgreSQL，启动自动迁移；备份与恢复命令见 `docs/16-备份与恢复.md`。
- 部署：`deploy/Dockerfile`（多阶段、非 root）、`deploy/docker-compose.yml`（PostgreSQL 17）、systemd 单元、Nginx 多节点路由示例（实验性）。
- CI：后端构建与全量测试、前端构建、mbpoll 与 pymodbus 互操作、示例客户端单测、依赖许可证检查、镜像构建、PostgreSQL 冒烟与备份恢复。

### 变更

- 2026-12-16 主线由「场景模板 → 课次 → 领取」改为「场景 → 展开实例」；课次、课堂总览、画布式模板及其数据表已摘除（提交 `6571956`），2026-12-18 摘除旧建实例路径 `POST /api/runs` 与 `SceneTemplates`。
- 2026-12-20 规模改造：网关端口 + 站号、统一调度器、紧凑历史与全局内存预算、列表面试分页、批量操作。
- 首课材料（`docs/10-首课实训.md`）、验收（`docs/11-温室采集验收.md`）、`docs/01`、`docs/03`、`docs/08`、`README` 已按场景路径改写，被摘除的课次 / 课堂总览 / 画布相关表述标注为已摘除；示例脚本 `samples/python-pymodbus/greenhouse_alarm.py` 不再依赖已摘除的实验接口，改为只读接线单与寄存器并在终端打印事件。
- 多节点相关文档（`docs/18` §3.7、`deploy/nginx/simyard-multi-node.conf`、README 配置表）改标为「实验性、尚未两机验收」，并写明已知限制。
- `deploy/docker-compose.yml` 镜像 tag 改为由 `deploy/.env` 的 `SIMYARD_IMAGE_TAG` 指定；新增 `.github/workflows/release.yml`（标签触发：校验版本号与 CHANGELOG、重跑测试、构建并推送多架构镜像到 ghcr.io）。

### 修复

- 干净 Debian 12 实测后修掉的部署问题：systemd 单元的 `MemoryDenyWriteExecute=true` 与 .NET JIT 的 W^X 冲突导致启动即段错误（已去掉该加固项）；`StateDirectory` 少一层导致 SQLite 目录不存在（改为 `simyard/data`，程序也会自动创建）；Compose 的宿主端口与容器内端口不一致导致学生拿到的连接信息连不上（宿主与容器端口改为一致，端口写进容器配置）；端口被占用时启动直接抛堆栈（改为识别端口冲突并给出可照着改的中文提示，退出码 2）；Compose 宿主机端口写死（改为 `SIMYARD_WEB_PORT` / `MQTT_PORT` / `MODBUS_PORT_START` / `MODBUS_PORT_END` 可配）。
- 登录失败限流：窗口内失败达到阈值即锁定「账号 + 来源 IP」与该来源 IP，锁定期内直接返回 429 并带 `Retry-After`，登录成功即清零；阈值由 `Security:LoginMaxAttempts` 等配置（默认 5 / 300 秒 / 60 秒，设为 0 不启用）。
- 安全响应头：补 `X-Content-Type-Options`、`X-Frame-Options`、`Referrer-Policy`、`Permissions-Policy` 与内容安全策略（`script-src 'self'`、`frame-ancestors 'none'`、实时通道放行 `ws:` / `wss:`）。
- 集群共享口令与 MQTT 凭据改用定长比较（`SecretComparer`），不再按字节提前退出。
- 健康检查 `/healthz` 探测数据库：可用返回 `{"status":"ok","database":"ok"}`，不可用返回 503 与 `{"status":"degraded","database":"unreachable"}`，让 Docker 与 systemd 能看出实例不可用。
- 生产日志不再逐条打印 EF Core SQL（`Microsoft.EntityFrameworkCore.Database.Command` 降为 Warning），迁移日志保留。
- 设备点位与寄存器地址改按「这台设备自己的参数」推导，不再用类型在默认参数下的静态清单：温度探头打开「质量寄存器」、温湿度 / 光照 / CO₂ 传感器打开质量点时，质量点现在会分到保持寄存器并出现在点表与接线单里；`exposeQualityPoint` 为 0 的设备地址不受影响。

### 已知问题与限制（发布前请读）

- 多节点为实验性能力，未两机验收：各节点未共享 Data Protection 密钥、跨节点创建受 CORS / 会话 Cookie 限制、批量接口与令牌兑换不跨节点。v0.1 只承诺单节点。
- 干净 Debian 12 从零部署已验收一次（2026-12-24，原生 + systemd 与 Docker Compose 两条路径，含跨机协议接入与 SQLite / PostgreSQL 备份恢复演练），详见 `docs/18-部署说明.md` §5。仍需实测的是：构建阶段需要外网（离线机器要先在别处构建镜像再 `docker load`）、多节点两机联调、整班压测与长稳。
- Cookie 无 `Secure` 标志，仅适用于受控局域网，公网请前置 HTTPS。
- 登录限流按进程计数，重启即清空；多节点部署时各节点各算各的。
- 真实仪表点表对照、Windows Modbus Poll 手测、MQTTX 投递延迟 P99、7 天长稳与整班压测未完成；`docs/20` 的 1000 实例数据为开发机实测，非承诺。
- 自动评分、成绩单、实验任务下发与证据复核、历史落盘、Unity 可视化、协议层故障注入不在本版本。
- 前端没有单元测试与 lint；单个 JS 包约 568 kB（gzip 约 169 kB），未做路由级拆包。

## 历史提交（0.1.0-rc.1 之前，未打标签）

早期里程碑与逐周进展只记录在 git 历史与 `docs/03-MVP计划.md`，本文件从 `0.1.0-rc.1` 起按版本维护。

[未发布]: https://github.com/myhfw003/simulation-equipment-platform/compare/v0.1.0-rc.1...HEAD
[0.1.0-rc.1]: https://github.com/myhfw003/simulation-equipment-platform/releases/tag/v0.1.0-rc.1
[GitHub Releases]: https://github.com/myhfw003/simulation-equipment-platform/releases
[Gitee 发行版]: https://gitee.com/myhfw003/simulation-equipment-platform/releases
