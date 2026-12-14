"""读取虚拟温湿度变送器并超限报警。

用法：
    pip install pymodbus
    python read_temperature.py --host 127.0.0.1 --port 1502 --limit 30

注意：pymodbus 3.10 起单元号参数由 slave 改名为 device_id，旧版本请相应调整。

寄存器表（M0 温室场景，见 docs/01-需求规格.md §7.4）：
    40001  保持寄存器 int16  温度 ×0.1℃
    40002  保持寄存器 uint16 湿度 ×0.1%RH
    40003  保持寄存器 uint16 风机转速给定 %
    40004  保持寄存器 uint16 风机实际转速 %
    00001  线圈        bool   风机启停
"""

import argparse
import time

from pymodbus.client import ModbusTcpClient

TEMPERATURE_ADDRESS = 0
HUMIDITY_ADDRESS = 1
FAN_ACTUAL_SPEED_ADDRESS = 3
FAN_RUN_COIL = 0


def read_once(client: ModbusTcpClient):
    """读 40001~40004，返回温度、湿度、实际转速。"""
    result = client.read_holding_registers(TEMPERATURE_ADDRESS, count=4, device_id=1)
    if result.isError():
        raise RuntimeError(f"读取失败：{result}")

    registers = result.registers
    return registers[0] / 10.0, registers[1] / 10.0, registers[2], registers[3]


def start_fan(client: ModbusTcpClient) -> None:
    """写线圈 00001 = ON。"""
    result = client.write_coil(FAN_RUN_COIL, True, device_id=1)
    if result.isError():
        raise RuntimeError(f"写线圈失败：{result}")


def main() -> None:
    parser = argparse.ArgumentParser(description="读取虚拟温湿度变送器")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=1502)
    parser.add_argument("--limit", type=float, default=30.0, help="温度报警阈值（℃）")
    parser.add_argument("--interval", type=float, default=1.0, help="采样间隔（秒）")
    parser.add_argument("--fan", action="store_true", help="启动时打开风机")
    args = parser.parse_args()

    client = ModbusTcpClient(args.host, port=args.port)
    client.connect()

    try:
        if args.fan:
            start_fan(client)
            print("已写线圈 00001 = ON，风机启动")

        while True:
            temperature, humidity, setpoint, actual_speed = read_once(client)
            print(
                f"温度 {temperature:6.1f} ℃    湿度 {humidity:6.1f} %RH    "
                f"风机 {actual_speed:3d} %",
                end="",
            )

            if temperature > args.limit:
                print(f"    ⚠ 超过阈值 {args.limit} ℃", end="")

            print()
            time.sleep(args.interval)
    finally:
        client.close()


if __name__ == "__main__":
    main()
