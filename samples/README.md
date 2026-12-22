# 学生侧示例客户端

这些示例代表「学生自己的程序」怎么连接平台。平台只提供设备侧，
连接、读写与超时处理都在示例里，学生的实训也照这个路子做。

| 目录 | 说明 | 里程碑 |
| --- | --- | --- |
| `python-pymodbus/` | Python + pymodbus 读取温湿度并超限报警 | v0.1（M0 完成后可用） |
| `python-paho/` | Python + paho-mqtt 订阅遥测、超限时下发风机命令 | v0.1 |
| `csharp-modbus/` | C# + NModbus4 读保持寄存器、MQTTnet 订阅遥测并下发风机命令 | v0.1 |

运行前先在平台的运行控制台取到连接信息（地址、端口、单元号、寄存器表）。

## Modbus 寄存器浏览器

没有 Windows 时替代 Modbus Poll：持续轮询、显示工程值、随手写点。

```bash
pip install pymodbus
python samples/python-pymodbus/modbus_browser.py --host 127.0.0.1 --port 1502
```

说明见 [docs/07-Modbus手测与点表核对](../docs/07-Modbus手测与点表核对.md)。

## 超温与停测报警

先在「场景」页建一个带质量点的温度探头场景（温度探头参数「质量寄存器」设为 1，可加一台风机与一条剧本故障让某支探头在指定仿真秒停测；`docs/10-首课实训.md` 的 A/B 场景就是这个格式），公开后学生展开得到自己的实例。把实例 ID 传给示例，密码在终端中输入；`--activate` 会让脚本先激活 Modbus（绑定本机来源 IP）。

```bash
python -m pip install pymodbus==3.16.3
python samples/python-pymodbus/greenhouse_alarm.py --url http://127.0.0.1:8080 --user lab_a --run-id 'run-xxxxxxxx' --seconds 100 --activate
```

脚本从接线单取温度点与质量点的地址、换算，一次连读相邻寄存器窗口，根据实际 Modbus 读数判定超温（默认 ≥ 35.0 ℃）、停测（质量 1）与恢复（停测后首次质量 0），按 `overheat: <pointId>` 的形式打印到终端。它不读取教师视角的故障真值，也没有观察上报（服务端接口已随课次摘除）。脚本退出不等于停止实例，结束后在实例页点「停止」。此示例只接本机仿真服务。

## MQTT 遥测订阅与命令下发

同一个实例的 MQTT 侧示例：取连接信息里的 Broker 地址、凭据与主题前缀，按接线单给出的遥测主题订阅，温度超限时向风机的命令主题发命令。

```bash
pip install paho-mqtt==2.1.0
python samples/python-paho/telemetry_dashboard.py --url http://127.0.0.1:8080 --user student1 --run-id '从实例页复制的实例 ID' --send-command
```

不带 `--send-command` 时只订阅、只打印；带上才会在温度达到 `--limit`（默认 30℃）时向风机发 `{"tags":{"run":1,"speedSetpoint":80}}`，回落后发 `{"tags":{"run":0}}`。温度质量不是正常时不做判断。断线与停测下的读数不可信，这正是要练的判断。此示例只接本机仿真服务，口令在终端输入。

## C# 上位机（Modbus 读数 + MQTT 命令）

一个控制台程序同时用两种协议：Modbus TCP 轮询保持寄存器得到温湿度与风机转速，
MQTT 订阅同一批遥测并排对照，温度超限时向风机的命令主题发命令。
依赖 NModbus4（MIT）与 MQTTnet（MIT），版本由仓库根目录的 `Directory.Packages.props` 统一管理。

```bash
dotnet run --project samples/csharp-modbus -- --user student1 --run-id '从实例页复制的实例 ID' --send-command
```

程序登录本机仿真服务，取实例的接线单与连接信息，再按接线单里的偏移、字数、字节序与倍率解码。
口令在终端输入，不回显、不落盘；结束时退出登录。

| 选项 | 含义 | 默认 |
| --- | --- | --- |
| `--url` | 本机仿真服务，只接受 `http://127.0.0.1:端口` | `http://127.0.0.1:8080` |
| `--user` | 实例归属者或参与者的登录名 | 必填 |
| `--run-id` | 实例页显示的实例 ID | 必填 |
| `--limit` | 温度超限阈值（℃） | 30 |
| `--seconds` | 运行时长（1–3600） | 30 |
| `--interval-ms` | 轮询间隔（100–60000） | 1000 |
| `--send-command` | 超限时真的向风机发命令 | 关 |

几点说明：

- 报警只对单位是 `℃` 的点位判定；湿度与转速照常打印，但不参与判定。
- 风机命令只在状态变化时发一次：任一温度超限发 `{"tags":{"run":1,"speedSetpoint":80}}`，全部回落后发 `{"tags":{"run":0}}`。
- Modbus 读数按点表倍率换算，分辨率受倍率限制（默认 0.1）；同一时刻的 MQTT 遥测是未取整的工程值，两者可能差一个分辨率。
- 只解码 `Int16` / `UInt16` / `Int32` / `UInt32` 的保持寄存器读点；其它类型会提示并跳过。
- 一次读窗口覆盖接线单里全部读点（地址从最小偏移到最大偏移加字数），不在同一轮里分多次读，避免把不同轮次的值拼在一起。
