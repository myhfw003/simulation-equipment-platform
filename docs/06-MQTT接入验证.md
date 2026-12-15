# MQTT 接入验证记录

本文记录 2026-12-14 当次 MQTT 协议层验证。历史结果不覆盖后续修改、真实课堂网络或 M1 整体验收。Modbus 记录见 [互操作测试报告](05-互操作测试报告.md)。

## 1. 目的

确认三件事：

1. 学生用标准 MQTT 客户端（MQTTX / paho / MQTTnet）能连上平台，读到遥测、下发命令，行为与真实设备一致。
2. 连接凭据无效时拒绝登录；凭据有效时仅可访问授权的实例主题。单实例的越界测试与两个活跃实例间的隔离要分别验证。
3. 点位语义与 Modbus 侧一致：写入立即生效，设备行为在后续仿真步体现。

## 2. 验证环境

| 项 | 值 |
| --- | --- |
| 日期 | 2026-12-14 |
| 运行时 | .NET 10 SDK，Debian 13 |
| Broker | MQTTnet 5.2.0.1603（`MQTTnet.Server`），平台内置 |
| 客户端 | MQTTnet 客户端；不能据此判定 MQTTX、paho 已通过 |
| 场景 | 温室教学箱默认模板，7 个组件，步长 0.1 秒 |

## 3. 自动化用例

当次 `tests/SimYard.Protocols.Mqtt.Tests` 记录了以下 8 项，补充场景见 §5.1。这里的数量不是当前测试集总数。

| # | 用例 | 期望 | 结果 |
| --- | --- | --- | --- |
| 1 | 遥测按采样周期发布到遥测主题 | 收到含 `tags.temperature` 与 `ts` 的 JSON | 通过 |
| 2 | 点位不变时也按周期上报遥测 | 不推进仿真仍收到遥测 | 通过 |
| 3 | 命令下发后点位立即生效 | `speedSetpoint` 立即为 55 | 通过 |
| 4 | 同名点位按设备隔离 | 加热器的 `run` 置 1，风机的 `run` 不受影响 | 通过 |
| 5 | 状态主题以保留消息发布在线状态 | 订阅即收到 `{"online":true}` | 通过 |
| 6 | 无效凭据被拒绝连接 | `MqttClientConnectResultCode.BadUserNameOrPassword` | 通过 |
| 7 | 越权订阅被拒绝 | 订阅结果 `NotAuthorized`，且收不到该主题消息 | 通过 |
| 8 | 越权发布被丢弃 | 订阅者收不到越权方发布的消息 | 通过 |

## 4. 端到端手工验证

只在本机启动独立的控制台仿真。确认本次启动成功后再连接；不共享凭据或保存包含凭据的输出。

```bash
dotnet run --project src/SimYard.Host --no-launch-profile -- --console --port 1502 --mqtt-port 18830
```

控制台输出（节选）：

```
  MQTT：tcp://127.0.0.1:18830（本次会话凭据已省略）
  MQTT 主题前缀：sim/console

MQTT 主题表
  设备        遥测                              命令
  th        sim/console/th/telemetry          sim/console/th/command
  fan       sim/console/fan/telemetry         sim/console/fan/command
  …
```

用 MQTTnet 客户端按本次控制台给出的凭据连接，订阅 `sim/console/th/telemetry` 与 `sim/console/fan/telemetry`：

```
[sim/console/th/telemetry]  {"ts":"2026-12-14T12:10:00.827Z","tags":{"temperature":20.8925,"humidity":60.6586}}
[sim/console/fan/telemetry] {"ts":"2026-12-14T12:10:00.827Z","tags":{"run":0,"speedSetpoint":100,"speedActual":0}}
```

向 `sim/console/fan/command` 发布 `{"tags":{"speedSetpoint":80}}`，下一条遥测即为：

```
[sim/console/fan/telemetry] {"ts":"2026-12-14T12:10:06.527Z","tags":{"run":0,"speedSetpoint":80,"speedActual":0}}
```

从记录能确认后续遥测中给定值变成了 80，但 `run` 仍为 0，不能据此判定风机启动或 10 秒内达到目标转速。消息抵达延迟需另测。

## 5. 验证中发现的问题（均已修正）

| # | 问题 | 原因 | 处理 |
| --- | --- | --- | --- |
| 1 | 越权订阅仍然被授予 | MQTTnet v5 中 `ProcessSubscription = false` 只表示「不处理」，客户端仍收到 `GrantedQoS1` | 改为设置 `Response.ReasonCode = NotAuthorized`，并补测试验证收不到消息 |
| 2 | 无效凭据的连接没有失败 | MQTTnet v5 客户端连接被拒时不抛异常，只在 `ConnectResult.ResultCode` 里给出原因码 | 测试改为断言 `ResultCode` |
| 3 | 同名点位被写到了别的组件 | 命令解析用的是全局「点位名 → 组件」表，多设备重名时后者覆盖前者 | 改为每台设备各自维护点位表，命令由收到消息的设备解析 |

第 3 条是设计缺陷而非实现细节：风机与加热器都有 `run` 点位，补光灯与温室过程都涉及 `power`，教学场景里很容易踩到。

## 5.1 后续补充的验证（2026-12-14 晚）

| 用例 | 期望 | 结果 |
| --- | --- | --- |
| 设备在服务端重启后自动重连并恢复收命令 | 重连后命令通道恢复 | 通过 |
| MQTT 3.1.1 客户端能连上并收到遥测 | 与 5.0 客户端行为一致 | 通过 |
| MQTT 3.1.1 客户端越权订阅被拒绝 | 连接被断开，拿不到订阅 | 通过 |

补做这三项时挖出两个问题：

1. **3.1.1 的越权订阅一度是失效的**。`Response.ReasonCode` 在 3.1.1 下不起作用，客户端照样拿到 `GrantedQoS1` 并真的订阅成功。改成按协议版本分流：3.1.1 客户端越权时直接断开连接。
2. **设备掉线后不重连**。Broker 只是「停监听」而没有断开已有连接时，客户端一直以为自己连着，不触发重连。Broker 停止时补上 `Dispose`，设备端再配 15 秒心跳。

## 6. 当次记录未覆盖的范围

- **MQTTX 手测**：需要在桌面环境用 MQTTX 连接，确认交互与保留消息表现符合直觉。
- **协议版本兼容**：MQTT 5.0 与 3.1.1 都已用 MQTTnet 客户端验证，但还没用第三方老客户端（如老版本 paho、EMQX）验证。
- **多实例并发**：单实例下错误凭据、越界主题不能替代双实例验证。持有他人的完整有效凭据与凭据无效是两种情况；仅凭实例凭据无法识别背后的自然人。另需测量局域网发布至 MQTTX 收到的 P99。
- **断线重连**：已实现（指数退避，上限 30 秒），但只验证了「服务端重启」这一种断线方式；「网线被拔」「Broker 崩溃」等场景未逐一验证。
- **背压与保留消息堆积**：遥测 QoS 0 且不保留，风险低，但未做压力测试。

## 7. 复现方式

```bash
dotnet test tests/SimYard.Protocols.Mqtt.Tests
```
