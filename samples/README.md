# 学生侧示例客户端

这些示例代表「学生自己的程序」怎么连接平台。平台只提供设备侧，
连接、读写与超时处理都在示例里，学生的实训也照这个路子做。

| 目录 | 说明 | 里程碑 |
| --- | --- | --- |
| `python-pymodbus/` | Python + pymodbus 读取温湿度并超限报警 | v0.1（M0 完成后可用） |
| `python-paho/` | Python + paho-mqtt 订阅遥测、超限时下发风机命令 | v0.1 |
| `csharp-modbus/` | C# 上位机示例 | M2 |

运行前先在平台的运行控制台取到连接信息（地址、端口、单元号、寄存器表）。

## Modbus 寄存器浏览器

没有 Windows 时替代 Modbus Poll：持续轮询、显示工程值、随手写点。

```bash
pip install pymodbus
python samples/python-pymodbus/modbus_browser.py --host 127.0.0.1 --port 1502
```

说明见 [docs/07-Modbus手测与点表核对](../docs/07-Modbus手测与点表核对.md)。

## 温室升温报警

先由老师发布「温室升温」，再以学生身份领取。将自己的实例 ID 传给示例，密码在终端中输入。可让脚本激活实验；首次激活之前不会开始推进热课时间。

```powershell
python -m pip install pymodbus==3.16.3
python samples/python-pymodbus/greenhouse_alarm.py --url http://127.0.0.1:8080 --user student1 --run-id '从工作台复制的实例ID' --activate
```

脚本从接线单取地址、换算和质量点，根据实际 Modbus 响应判定超温、停采、恢复，使用同一学生会话提交观察。它不会读取教师的真值时间线，也不会把旧温度或整条通信链路中断当作某支探头的新读数。课次停掉后重新领取，换新实例 ID 可重做。此示例只接本机仿真服务。

## MQTT 遥测订阅与命令下发

同一个实例的 MQTT 侧示例：取连接信息里的 Broker 地址、凭据与主题前缀，按接线单给出的遥测主题订阅，温度超限时向风机的命令主题发命令。

```bash
pip install paho-mqtt==2.1.0
python samples/python-paho/telemetry_dashboard.py --url http://127.0.0.1:8080 --user student1 --run-id '从实例页复制的实例 ID' --send-command
```

不带 `--send-command` 时只订阅、只打印；带上才会在温度达到 `--limit`（默认 30℃）时向风机发 `{"tags":{"run":1,"speedSetpoint":80}}`，回落后发 `{"tags":{"run":0}}`。温度质量不是正常时不做判断。断线与停测下的读数不可信，这正是要练的判断。此示例只接本机仿真服务，口令在终端输入。
