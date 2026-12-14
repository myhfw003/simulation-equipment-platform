"""Modbus 寄存器浏览器：在没有 Windows 的机器上替代 Modbus Poll。

Modbus Poll 是 Windows 下最常用的 Modbus 主站工具，但实训机房未必都是
Windows。这个脚本提供它最核心的能力：持续轮询一块地址区间，把原始值与
工程值并排显示，并允许随手写线圈或寄存器。

用法：
    pip install pymodbus
    python modbus_browser.py --host 127.0.0.1 --port 1502

带点表（可选）——JSON 格式，key 是点表名字，value 是说明：

    {
      "temperature": {"area": "holding", "address": 0, "type": "int16",
                      "scale": 0.1, "unit": "℃"},
      "fanRun":     {"area": "coil",    "address": 0}
    }

    python modbus_browser.py --map points.json

交互命令（回车执行，直接回车表示只看不动手）：

    w coil 0 1        写线圈 00001 = ON
    w holding 2 800  写保持寄存器 40003 = 800
    q                 退出
"""

import argparse
import json
import select
import sys
import time

from pymodbus.client import ModbusTcpClient

AREA_HOLDING = "holding"
AREA_COIL = "coil"
AREA_INPUT = "input"

# 各区域的地址基准，用于显示成学生熟悉的 40001 / 30001 / 00001 形式
AREA_BASE = {AREA_HOLDING: 40001, AREA_INPUT: 30001, AREA_COIL: 1}


def display_width(text: str) -> int:
    """显示宽度：中文与全角字符按两格算。"""
    return sum(2 if ord(char) > 0x2E80 else 1 for char in text)


def pad(text: str, width: int) -> str:
    """按显示宽度左对齐补空格。"""
    return text + " " * max(0, width - display_width(text))


def read_area(client: ModbusTcpClient, area: str, address: int, count: int, unit: int):
    """读一块地址区间。返回原始值列表；失败时返回 None。"""
    if area == AREA_COIL:
        result = client.read_coils(address, count=count, device_id=unit)
        values = result.bits[:count] if not result.isError() else None
    elif area == AREA_INPUT:
        result = client.read_input_registers(address, count=count, device_id=unit)
        values = result.registers if not result.isError() else None
    else:
        result = client.read_holding_registers(address, count=count, device_id=unit)
        values = result.registers if not result.isError() else None

    if values is None:
        return None

    return list(values)


def to_signed(value: int) -> int:
    """16 位寄存器按有符号解释。"""
    return value - 0x10000 if value >= 0x8000 else value


def render(client: ModbusTcpClient, points: list, unit: int) -> list:
    """读一遍所有点，返回渲染好的行。"""
    rows = []

    for point in points:
        area = point.get("area", AREA_HOLDING)
        address = point["address"]
        kind = point.get("type", "uint16")
        scale = point.get("scale", 1)
        unit_text = point.get("unit", "")

        values = read_area(client, area, address, 1, unit)
        if area == AREA_COIL:
            display_address = f"{AREA_BASE[AREA_COIL] + address:05d}"
        else:
            display_address = str(AREA_BASE.get(area, 1) + address)

        if values is None:
            rows.append((point["name"], str(display_address), "--", "读取失败"))
            continue

        raw = values[0]
        if kind == "bool":
            shown = "ON" if raw else "OFF"
        elif kind == "int16":
            shown = f"{to_signed(raw) * scale:g} {unit_text}"
        else:
            shown = f"{raw * scale:g} {unit_text}"

        rows.append((point["name"], str(display_address), f"{raw}", shown))

    return rows


def print_table(rows: list) -> None:
    """打印表格。"""
    print(pad("点位", 20) + pad("地址", 10) + pad("原始值", 10) + "工程值")
    print("-" * 52)

    for name, address, raw, shown in rows:
        print(pad(name, 20) + pad(address, 10) + pad(raw, 10) + shown)

    print(f"\n{time.strftime('%H:%M:%S')} 刷新中…… Ctrl+C 退出")


def handle_command(client: ModbusTcpClient, line: str, unit: int) -> bool:
    """处理一条交互命令。返回 False 表示要退出。"""
    parts = line.split()

    if not parts:
        return True

    command = parts[0].lower()

    if command == "q":
        return False

    if command != "w" or len(parts) != 4:
        print("命令格式：w <coil|holding> <地址> <值>，或 q 退出")
        return True

    area = parts[1].lower()
    address = int(parts[2], 0)
    value = int(parts[3], 0)

    if area == AREA_COIL:
        result = client.write_coil(address, value != 0, device_id=unit)
    else:
        result = client.write_register(address, value, device_id=unit)

    print("写入成功" if not result.isError() else f"写入失败：{result}")
    return True


def default_points() -> list:
    """默认点表：与 docs/01-需求规格.md §7.4 的温室场景一致。"""
    return [
        {"name": "温度", "area": AREA_HOLDING, "address": 0, "type": "int16", "scale": 0.1, "unit": "℃"},
        {"name": "湿度", "area": AREA_HOLDING, "address": 1, "type": "uint16", "scale": 0.1, "unit": "%RH"},
        {"name": "风机转速给定", "area": AREA_HOLDING, "address": 2, "type": "uint16", "scale": 1, "unit": "%"},
        {"name": "风机实际转速", "area": AREA_HOLDING, "address": 3, "type": "uint16", "scale": 1, "unit": "%"},
        {"name": "风机启停", "area": AREA_COIL, "address": 0, "type": "bool"},
    ]


def main() -> int:
    parser = argparse.ArgumentParser(description="Modbus 寄存器浏览器")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=1502)
    parser.add_argument("--unit", type=int, default=1)
    parser.add_argument("--interval", type=float, default=1.0, help="轮询间隔（秒）")
    parser.add_argument("--map", help="点表 JSON 文件")
    args = parser.parse_args()

    if args.map:
        with open(args.map, "r", encoding="utf-8") as handle:
            content = json.load(handle)

        points = [{"name": name, **config} for name, config in content.items()]
    else:
        points = default_points()

    client = ModbusTcpClient(args.host, port=args.port, timeout=2)

    try:
        client.connect()
    except Exception as error:  # noqa: BLE001 - 面向命令行用户，报错直白些
        print(f"连接 {args.host}:{args.port} 失败：{error}")
        return 1

    print(f"已连接 {args.host}:{args.port}，单元号 {args.unit}。Ctrl+C 退出。\n")

    try:
        while True:
            rows = render(client, points, args.unit)
            print_table(rows)

            # 有输入就读一行，没有就接着轮询。
            ready, _, _ = select.select([sys.stdin], [], [], args.interval)
            if ready:
                line = sys.stdin.readline()
                if not line:
                    break

                if not handle_command(client, line.strip(), args.unit):
                    break
    except KeyboardInterrupt:
        pass
    finally:
        client.close()

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
