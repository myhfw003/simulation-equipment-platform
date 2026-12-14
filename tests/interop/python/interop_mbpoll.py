"""用独立命令行客户端 mbpoll 验证本次启动的温室仿真。"""

from __future__ import annotations

import re
import shutil
import subprocess
import sys
import time

from interop_host import HOST, Simulator, simulation


def require(ok: bool, name: str) -> None:
    if not ok:
        raise RuntimeError(name)
    print(f"[PASS] {name}")


def parse_values(output: str, address: int, count: int) -> list[int]:
    rows = re.findall(r"\[(\d+)\]:\s+(-?\d+)", output)
    if [int(key) for key, _ in rows] != list(range(address, address + count)):
        raise RuntimeError("mbpoll 输出为空或寄存器地址、数量不符。")
    return [int(value) for _, value in rows]


def read_timed_out(output: str) -> bool:
    # mbpoll 的启动参数也可能显示 timeout；必须是真正的读等待超时。
    return (bool(re.search(r"(?:connection timed out|read[^\n]*(?:timed out|timeout))", output, re.I))
            and not re.search(r"<|\[\d+\]:|refused|reset|closed|broken pipe|connect(?:ing)? failed", output, re.I))


def run_checks(simulator: Simulator) -> None:
    def poll(kind: int, address: int, *values: int, count: int = 1, unit: int = 1,
             options=(), expected_error: bool = False) -> str:
        port = simulator.port(write=bool(values))
        args = ["mbpoll", "-m", "tcp", HOST, "-p", str(port), "-a", str(unit),
                "-0", "-1", "-t", str(kind), "-r", str(address), *options]
        args += [str(value) for value in values] if values else ["-c", str(count)]
        result = subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                text=True, timeout=8, check=not expected_error)
        simulator.port()
        return result.stdout

    def read(kind: int, address: int, count: int = 1) -> list[int]:
        return parse_values(poll(kind, address, count=count), address, count)

    deadline = time.monotonic() + 15
    values = read(4, 0, 4)
    while values[0] == 0 and time.monotonic() < deadline:
        time.sleep(0.2)
        values = read(4, 0, 4)
    simulator.confirm_sample(values)
    require(len(values) == 4, "温室四个保持寄存器样本有效")
    require(read(0, 0)[0] in (0, 1), "读线圈 00001")
    poll(0, 0, 1)
    require(read(0, 0) == [1], "写线圈 00001 后读回")
    poll(4, 2, 80)
    require(read(4, 2) == [80], "写保持寄存器 40003 后读回")

    before = read(4, 0)
    poll(4, 0, 30)
    after = read(4, 0)
    require(before == after and 150 <= after[0] <= 600, "只读温度未被改写")

    response = poll(4, 99, options=("-v",), expected_error=True)
    require(bool(re.search(r"<83>\s*<02>", response)), "未映射地址返回异常 02")
    silent = poll(4, 0, unit=2, options=("-o", "2"), expected_error=True)
    require(read_timed_out(silent), "单元号不匹配时收到超时而非数据或断开")
    multi = poll(4, 0, 30, 60)
    require("Written 2 references" in multi, "写多个保持寄存器")


def main() -> int:
    if not shutil.which("mbpoll"):
        print("需要先安装 mbpoll。", file=sys.stderr)
        return 2
    try:
        with simulation() as simulator:
            run_checks(simulator)
    except (RuntimeError, ValueError, OSError, subprocess.SubprocessError) as error:
        print(f"[FAIL] {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
