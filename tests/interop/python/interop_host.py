"""仅启动本仓库的回环仿真；不通过端口探测判断服务归属。"""

from __future__ import annotations

import os
from contextlib import contextmanager
from pathlib import Path
from queue import Empty, Queue
import secrets
import subprocess
from threading import Thread

ROOT = Path(__file__).resolve().parents[3]
PROJECT = ROOT / "src" / "SimYard.Host"
HOST = "127.0.0.1"


class Simulator:
    def __init__(self, process: subprocess.Popen, nonce: str, ready: bytes):
        parts = ready.split()
        if (len(parts) != 4 or parts[:3] != [b"SIMYARD_READY", nonce.encode("ascii"), str(process.pid).encode("ascii")]
                or not parts[3].isdigit() or not 1024 <= int(parts[3]) <= 65535):
            raise RuntimeError("无法确认本次仿真进程及其动态端口，未连接。")
        self._process = process
        self._port = int(parts[3])
        self._sample_ok = False
        self.port()  # 就绪后若进程已经退出，不允许开始测试。

    def port(self, *, write: bool = False) -> int:
        if self._process.poll() is not None:
            raise RuntimeError("本次仿真进程已退出，停止互操作。")
        if write and not self._sample_ok:
            raise RuntimeError("未确认温室样本，禁止写入。")
        return self._port

    def confirm_sample(self, values: list[int]) -> None:
        self._sample_ok = (len(values) == 4 and all(type(value) is int for value in values)
                           and 150 <= values[0] <= 600 and 0 <= values[1] <= 1000
                           and 0 <= values[2] <= 100 and 0 <= values[3] <= 100)
        if not self._sample_ok:
            raise RuntimeError("温室寄存器样本无效，禁止写入。")


@contextmanager
def simulation():
    if "SIMYARD_PORT" in os.environ or "SIMYARD_PROJECT" in os.environ:
        raise RuntimeError("不接受 SIMYARD_PORT 或 SIMYARD_PROJECT，请移除后重试。")
    timeout = int(os.environ.get("SIMYARD_TIMEOUT", "90"))
    if not 1 <= timeout <= 600:
        raise ValueError("SIMYARD_TIMEOUT 应为 1 到 600 秒。")

    # 直接运行 DLL，不使用 dotnet run 的包装进程，也不读取本机 launchSettings。
    subprocess.run(["dotnet", "build", str(PROJECT / "SimYard.Host.csproj"), "-c", "Release", "--no-restore"],
                   cwd=ROOT, check=True)
    dll = PROJECT / "bin" / "Release" / "net10.0" / "SimYard.Host.dll"
    nonce = secrets.token_hex(16)
    with subprocess.Popen(["dotnet", str(dll), "--console", "--interop-ready", nonce],
                          cwd=ROOT, stdin=subprocess.PIPE, stdout=subprocess.PIPE) as process:
        ready = Queue(maxsize=1)

        def read_output():
            for line in process.stdout:
                if line.startswith(b"SIMYARD_READY"):
                    ready.put(line)
                    break
            else:
                ready.put(b"")
            for _ in process.stdout:
                pass  # 继续排空管道，不转发控制台内容。

        Thread(target=read_output, daemon=True).start()
        try:
            try:
                message = ready.get(timeout=timeout)
            except Empty:
                raise RuntimeError("没有收到本次仿真的就绪确认，未连接。") from None
            yield Simulator(process, nonce, message)
        finally:
            process.stdin.close()
            try:
                process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()
