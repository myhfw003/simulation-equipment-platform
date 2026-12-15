"""仅在本仓库动态启动的温室仿真上做 pymodbus 互操作检查。"""

from __future__ import annotations

import socket
import struct
import subprocess
from typing import TYPE_CHECKING
import sys
import time

from interop_host import HOST, Simulator, simulation

if TYPE_CHECKING:
    from pymodbus.client import ModbusTcpClient

UNIT_ID = 1

results: list[tuple[bool, str]] = []


def check(name: str, condition: bool, detail: str = "") -> None:
    results.append((condition, name))
    mark = "PASS" if condition else "FAIL"
    print(f"[{mark}] {name}" + (f"    {detail}" if detail else ""))


class NoReplyTimeout(TimeoutError):
    """已连接并发送完成，等待响应首字节超时。"""


def raw_request(simulator: Simulator, pdu: bytes, unit_id: int = UNIT_ID, timeout: float = 3.0) -> bytes:
    """直接发一帧 Modbus TCP，返回响应 PDU。"""
    frame = struct.pack(">HHHB", 1, 0, len(pdu) + 1, unit_id) + pdu
    with socket.create_connection((HOST, simulator.port()), timeout=timeout) as sock:
        sock.sendall(frame)
        header = b""
        while len(header) < 7:
            try:
                chunk = sock.recv(7 - len(header))
            except socket.timeout as error:
                if not header:
                    raise NoReplyTimeout() from error
                raise
            if not chunk:
                raise ConnectionError("连接被关闭")
            header += chunk
        _, _, length, _ = struct.unpack(">HHHB", header)
        body = b""
        while len(body) < length - 1:
            chunk = sock.recv(length - 1 - len(body))
            if not chunk:
                raise ConnectionError("连接被关闭")
            body += chunk
        return body


def error_code(response) -> int:
    """从 pymodbus 的异常响应里取出异常码。"""
    for attribute in ("exception_code", "error_code"):
        value = getattr(response, attribute, None)
        if isinstance(value, int):
            return value
    return 0


def wait_for_first_sample(client: ModbusTcpClient, timeout: float = 15.0) -> bool:
    """等第一个采样周期过去，测量值才有内容。"""
    deadline = time.time() + timeout
    while time.time() < deadline:
        result = client.read_holding_registers(0, count=2, device_id=UNIT_ID)
        if not result.isError() and len(result.registers) == 2 and result.registers[0] != 0:
            return True
        time.sleep(0.2)
    return False


def run_checks(client: ModbusTcpClient, simulator: Simulator) -> None:
    # 0. 等待第一个采样周期
    sampled = wait_for_first_sample(client)
    check("变送器完成首次采样", sampled)
    if not sampled:
        return

    # 1. 读保持寄存器 40001~40004
    result = client.read_holding_registers(0, count=4, device_id=UNIT_ID)
    if result.isError():
        check("读保持寄存器 40001~40004", False, str(result))
        return
    else:
        registers = result.registers
        simulator.confirm_sample(registers)
        temperature = registers[0] / 10
        humidity = registers[1] / 10
        check(
            "读保持寄存器 40001~40004",
            15 <= temperature <= 60 and 0 <= humidity <= 100,
            f"温度 {temperature:.1f} ℃，湿度 {humidity:.1f} %RH",
        )

    # 2. 写寄存器 40003（风机转速给定），紧接着读回
    simulator.port(write=True)
    result = client.write_register(2, 55, device_id=UNIT_ID)
    check("写保持寄存器 40003", not result.isError(), str(result) if result.isError() else "")
    result = client.read_holding_registers(2, count=1, device_id=UNIT_ID)
    check(
        "写后立即读回 40003 为写入值",
        not result.isError() and result.registers[0] == 55,
        f"读到 {result.registers[0] if not result.isError() else '异常'}",
    )

    # 3. 写线圈 00001（风机启停）
    simulator.port(write=True)
    result = client.write_coil(0, True, device_id=UNIT_ID)
    check("写线圈 00001", not result.isError(), str(result) if result.isError() else "")
    result = client.read_coils(0, count=1, device_id=UNIT_ID)
    check(
        "写后立即读回 00001 为 ON",
        not result.isError() and result.bits[0],
        f"读到 {result.bits if not result.isError() else '异常'}",
    )

    # 4. 写多寄存器（数量 1）
    simulator.port(write=True)
    result = client.write_registers(2, [45], device_id=UNIT_ID)
    check("写多寄存器 40003", not result.isError(), str(result) if result.isError() else "")

    # 5. 未映射的寄存器区返回异常 02
    result = client.read_input_registers(0, count=1, device_id=UNIT_ID)
    check(
        "读输入寄存器（未映射）返回异常 02",
        result.isError() and error_code(result) == 2,
        f"异常码 {error_code(result)}",
    )

    result = client.read_discrete_inputs(0, count=1, device_id=UNIT_ID)
    check(
        "读离散输入（未映射）返回异常 02",
        result.isError() and error_code(result) == 2,
        f"异常码 {error_code(result)}",
    )

    # 6. 未映射的地址返回异常 02
    result = client.read_holding_registers(100, count=1, device_id=UNIT_ID)
    check(
        "读未映射地址返回异常 02",
        result.isError() and error_code(result) == 2,
        f"异常码 {error_code(result)}",
    )

    # 7. 非法功能码返回异常 01
    response = raw_request(simulator, struct.pack(">BB", 0x7F, 0x00))
    check(
        "非法功能码返回异常 01",
        response[0] == 0xFF and response[1] == 0x01,
        f"功能码 0x{response[0]:02X}，异常码 0x{response[1]:02X}",
    )

    # 8. 单元号不匹配时从站不响应（真实从站行为）
    try:
        raw_request(simulator, struct.pack(">BHH", 0x03, 0x00, 0x01), unit_id=2, timeout=2.0)
        check("单元号不匹配时不响应", False, "从站意外地响应了")
    except NoReplyTimeout:
        simulator.port()
        check("单元号不匹配时不响应", True, "超时无响应，符合预期")


def main() -> int:
    try:
        from pymodbus.client import ModbusTcpClient
        from pymodbus.exceptions import ModbusIOException
    except ImportError:
        print("需要先安装 pymodbus，见 tests/interop/README.md。", file=sys.stderr)
        return 2

    results.clear()
    try:
        with simulation() as simulator:
            client = ModbusTcpClient(HOST, port=simulator.port(), timeout=5)
            try:
                if not client.connect():
                    raise RuntimeError("无法连接本次仿真。")
                run_checks(client, simulator)
                simulator.port()
            finally:
                client.close()
    except (OSError, ValueError, RuntimeError, ModbusIOException, subprocess.SubprocessError) as error:
        print(f"[FAIL] {error}", file=sys.stderr)
        return 1

    failed = [name for ok, name in results if not ok]
    print()
    print(f"共 {len(results)} 项，通过 {len(results) - len(failed)} 项，失败 {len(failed)} 项")
    for name in failed:
        print(f"  失败：{name}")

    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
