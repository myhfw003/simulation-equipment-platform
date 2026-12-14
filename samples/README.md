# 学生侧示例客户端

这些示例代表「学生自己的程序」怎么连接平台。平台只提供设备侧，
连接、读写与超时处理都在示例里，学生的实训也照这个路子做。

| 目录 | 说明 | 里程碑 |
| --- | --- | --- |
| `python-pymodbus/` | Python + pymodbus 读取温湿度并超限报警 | v0.1（M0 完成后可用） |
| `csharp-modbus/` | C# 上位机示例 | M2 |

运行前先在平台的运行控制台取到连接信息（地址、端口、单元号、寄存器表）。

## Modbus 寄存器浏览器

没有 Windows 时替代 Modbus Poll：持续轮询、显示工程值、随手写点。

```bash
pip install pymodbus
python samples/python-pymodbus/modbus_browser.py --host 127.0.0.1 --port 1502
```

说明见 [docs/07-Modbus手测与点表核对](../docs/07-Modbus手测与点表核对.md)。
