"""SimYard Modbus 从站的 pymodbus 互操作验证。

脚本自己拉起一个仿真实例，用第三方客户端 pymodbus 按真实报文读写，
验证从站对独立实现的兼容性——不是自测框架里的自洽。

用法：
    pip install pymodbus
    python tests/interop/python/interop_pymodbus.py

环境变量：
    SIMYARD_PORT      从站端口，默认 15021
    SIMYARD_PROJECT   宿主项目路径，默认 src/SimYard.Host
    SIMYARD_TIMEOUT   等待从站就绪的秒数，默认 90
"""

from __future__ import annotations

import os
import socket
import struct
import subprocess
import sys
import time
from pathlib import Path

try:
    from pymodbus.client import ModbusTcpClient
    from pymodbus.exceptions import ModbusIOException
except ImportError:  # pragma: no cover
    print("需要先安装 pymodbus：pip install pymodbus", file=sys.stderr)
    sys.exit(2)

REPO_ROOT = Path(__file__).resolve().parents[3]
PORT = int(os.environ.get("SIMYARD_PORT", "15021"))
PROJECT = os.environ.get("SIMYARD_PROJECT", str(REPO_ROOT / "src" / "SimYard.Host"))
STARTUP_TIMEOUT = int(os.environ.get("SIMYARD_TIMEOUT", "90"))

UNIT_ID = 1

results: list[tuple[bool, str]] = []


def check(name: str, condition: bool, detail: str = "") -> None:
    results.append((condition, name))
    mark = "PASS" if condition else "FAIL"
    print(f"[{mark}] {name}" + (f"    {detail}" if detail else ""))


def wait_for_port(port: int, timeout: int) -> bool:
    deadline = time.time() + timeout
    while time.time() < deadline:
        try:
            with socket.create_connection(("127.0.0.1", port), timeout=1):
                return True
        except OSError:
            time.sleep(0.3)
    return False


def raw_request(pdu: bytes, unit_id: int = UNIT_ID, timeout: float = 3.0) -> bytes:
    """直接发一帧 Modbus TCP，返回响应 PDU。"""
    frame = struct.pack(">HHHB", 1, 0, len(pdu) + 1, unit_id) + pdu
    with socket.create_connection(("127.0.0.1", PORT), timeout=timeout) as sock:
        sock.sendall(frame)
        header = b""
        while len(header) < 7:
            chunk = sock.recv(7 - len(header))
            if not chunk:
                raise ModbusIOException("连接被关闭")
            header += chunk
        _, _, length, _ = struct.unpack(">HHHB", header)
        body = b""
        while len(body) < length - 1:
            chunk = sock.recv(length - 1 - len(body))
            if not chunk:
                raise ModbusIOException("连接被关闭")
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
        if not result.isError() and result.registers[0] != 0:
            return True
        time.sleep(0.2)
    return False


def run_checks(client: ModbusTcpClient) -> None:
    # 0. 等待第一个采样周期
    check("变送器完成首次采样", wait_for_first_sample(client))

    # 1. 读保持寄存器 40001~40004
    result = client.read_holding_registers(0, count=4, device_id=UNIT_ID)
    if result.isError():
        check("读保持寄存器 40001~40004", False, str(result))
    else:
        registers = result.registers
        temperature = registers[0] / 10
        humidity = registers[1] / 10
        check(
            "读保持寄存器 40001~40004",
            15 <= temperature <= 60 and 0 <= humidity <= 100,
            f"温度 {temperature:.1f} ℃，湿度 {humidity:.1f} %RH",
        )

    # 2. 写寄存器 40003（风机转速给定），紧接着读回
    result = client.write_register(2, 55, device_id=UNIT_ID)
    check("写保持寄存器 40003", not result.isError(), str(result) if result.isError() else "")
    result = client.read_holding_registers(2, count=1, device_id=UNIT_ID)
    check(
        "写后立即读回 40003 为写入值",
        not result.isError() and result.registers[0] == 55,
        f"读到 {result.registers[0] if not result.isError() else '异常'}",
    )

    # 3. 写线圈 00001（风机启停）
    result = client.write_coil(0, True, device_id=UNIT_ID)
    check("写线圈 00001", not result.isError(), str(result) if result.isError() else "")
    result = client.read_coils(0, count=1, device_id=UNIT_ID)
    check(
        "写后立即读回 00001 为 ON",
        not result.isError() and result.bits[0],
        f"读到 {result.bits if not result.isError() else '异常'}",
    )

    # 4. 写多寄存器（数量 1）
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
    response = raw_request(struct.pack(">BB", 0x7F, 0x00))
    check(
        "非法功能码返回异常 01",
        response[0] == 0xFF and response[1] == 0x01,
        f"功能码 0x{response[0]:02X}，异常码 0x{response[1]:02X}",
    )

    # 8. 单元号不匹配时从站不响应（真实从站行为）
    try:
        raw_request(struct.pack(">BHH", 0x03, 0x00, 0x01), unit_id=2, timeout=2.0)
        check("单元号不匹配时不响应", False, "从站意外地响应了")
    except (OSError, ModbusIOException):
        check("单元号不匹配时不响应", True, "超时无响应，符合预期")


def main() -> int:
    print(f"启动仿真实例：dotnet run --project {PROJECT} -- --console --port {PORT}")
    server = subprocess.Popen(
        [
            "dotnet",
            "run",
            "--project",
            PROJECT,
            "--",
            "--console",
            "--port",
            str(PORT),
        ],
        cwd=REPO_ROOT,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
    )

    try:
        if not wait_for_port(PORT, STARTUP_TIMEOUT):
            print(f"从站未能在 {STARTUP_TIMEOUT} 秒内就绪", file=sys.stderr)
            return 1

        client = ModbusTcpClient("127.0.0.1", port=PORT, timeout=5)
        client.connect()
        try:
            run_checks(client)
        finally:
            client.close()
    finally:
        server.terminate()
        try:
            server.wait(timeout=10)
        except subprocess.TimeoutExpired:
            server.kill()

    failed = [name for ok, name in results if not ok]
    print()
    print(f"共 {len(results)} 项，通过 {len(results) - len(failed)} 项，失败 {len(failed)} 项")
    for name in failed:
        print(f"  失败：{name}")

    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
