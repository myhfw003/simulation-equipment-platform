"""读取虚拟温湿度变送器并超限报警。

用法：
    pip install pymodbus
    python read_temperature.py --host 127.0.0.1 --port 1502 --limit 30

寄存器表（需求规格 §7.4，草案）：
    40001 保持寄存器 int16  温度 ×0.1℃
    40002 保持寄存器 uint16 湿度 ×0.1%RH
"""

import argparse
import time

from pymodbus.client import ModbusTcpClient

TEMPERATURE_ADDRESS = 0
HUMIDITY_ADDRESS = 1


def read_once(client: ModbusTcpClient):
    result = client.read_holding_registers(TEMPERATURE_ADDRESS, count=2, slave=1)
    if result.isError():
        raise RuntimeError(f"读取失败：{result}")

    raw = result.registers
    # int16 高字在前：温度；uint16 湿度
    temperature = raw[0] / 10.0
    humidity = raw[1] / 10.0
    return temperature, humidity


def main() -> None:
    parser = argparse.ArgumentParser(description="读取虚拟温湿度变送器")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=1502)
    parser.add_argument("--limit", type=float, default=30.0, help="温度报警阈值（℃）")
    parser.add_argument("--interval", type=float, default=1.0, help="采样间隔（秒）")
    args = parser.parse_args()

    client = ModbusTcpClient(args.host, port=args.port)
    client.connect()

    try:
        while True:
            temperature, humidity = read_once(client)
            print(f"温度 {temperature:6.1f} ℃    湿度 {humidity:6.1f} %RH", end="")

            if temperature > args.limit:
                print(f"    ⚠ 超过阈值 {args.limit} ℃", end="")

            print()
            time.sleep(args.interval)
    finally:
        client.close()


if __name__ == "__main__":
    main()
