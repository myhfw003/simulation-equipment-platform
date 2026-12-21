"""本机整班负载冒烟：同时开 N 个实例，各自激活 Modbus 端口并连续轮询，统计延迟分位与进程资源。

只连本机回环的 Host；不碰其他实例，结束时停掉自己开的实例。
规模实验（200 / 500 / 1000 实例）需要 Host 放开配额后启动，例如：
    Runs__MaxPerUser=0 Runs__MaxTotal=0 Runs__MaxDurationMinutes=0 dotnet run --project src/SimYard.Host ...
用法：
    python3 scripts/load-smoke.py --url http://127.0.0.1:8080 --user admin --runs 200 --seconds 30 --pid <Host pid>
口令在终端输入（或设环境变量 SIMYARD_PASSWORD）。
"""
from __future__ import annotations

import argparse
import getpass
import http.cookiejar
import json
import os
import socket
import struct
import threading
import time
import urllib.error
import urllib.request

BULK_CREATE_CHUNK = 50   # 单次批量展开上限（后端 MaxBulkCount）
BULK_ACTION_CHUNK = 200  # 批量激活 / 停止上限（后端 MaxBatchSize）


def request(opener, url, method="GET", body=None):
    data = None if body is None else json.dumps(body).encode("utf-8")
    req = urllib.request.Request(url, data=data, method=method)
    if data is not None:
        req.add_header("Content-Type", "application/json")
    try:
        with opener.open(req, timeout=30) as response:
            payload = response.read()
            return response.status, (json.loads(payload) if payload else None)
    except urllib.error.HTTPError as exc:
        return exc.code, None


class ModbusClient:
    """一条长连接反复读保持寄存器；连接失败或响应异常后下次重连。"""

    def __init__(self, host: str, port: int, unit: int, start: int = 0, count: int = 2):
        self.host, self.port, self.unit = host, port, unit
        self.start, self.count = start, count
        self.sock: socket.socket | None = None
        self.tid = 0

    def close(self):
        if self.sock is not None:
            try:
                self.sock.close()
            except OSError:
                pass
            self.sock = None

    def _connect(self):
        self.close()
        self.sock = socket.create_connection((self.host, self.port), timeout=3)
        self.sock.settimeout(3)

    def _recv_exact(self, size: int) -> bytes:
        data = b""
        while len(data) < size:
            chunk = self.sock.recv(size - len(data))
            if not chunk:
                raise OSError("连接被关闭")
            data += chunk
        return data

    def read(self) -> None:
        if self.sock is None:
            self._connect()
        self.tid = (self.tid + 1) & 0xFFFF
        # MBAP 头 7 字节：事务号(2) 协议号(2)=0 长度(2)=站号+PDU 字节数 站号(1)；PDU：03 起始(2) 数量(2)
        frame = struct.pack(">HHHBBHH", self.tid, 0, 6, self.unit, 3, self.start, self.count)
        self.sock.sendall(frame)
        head = self._recv_exact(7)
        length = struct.unpack(">H", head[4:6])[0]
        pdu = self._recv_exact(length - 1)
        if len(pdu) < 2 or pdu[0] != 3 or pdu[1] != self.count * 2:
            raise OSError(f"异常响应 {pdu.hex()}")


def percentile(sorted_values: list[float], fraction: float) -> float:
    if not sorted_values:
        return 0.0
    index = min(len(sorted_values) - 1, max(0, int(round((len(sorted_values) - 1) * fraction))))
    return sorted_values[index]


def process_usage(pid: int) -> tuple[float, float] | None:
    """返回 (累计 CPU 秒, RSS MB)；读不到返回 None。"""
    try:
        with open(f"/proc/{pid}/stat", "r", encoding="utf-8") as handle:
            fields = handle.read().rsplit(")", 1)[1].split()
        cpu_seconds = (int(fields[11]) + int(fields[12])) / os.sysconf("SC_CLK_TCK")
        return cpu_seconds, 0.0
    except (OSError, IndexError, ValueError):
        return None


def process_rss_mb(pid: int) -> float:
    try:
        with open(f"/proc/{pid}/status", "r", encoding="utf-8") as handle:
            for line in handle:
                if line.startswith("VmRSS:"):
                    return int(line.split()[1]) / 1024.0
    except (OSError, IndexError, ValueError):
        pass
    return 0.0


def create_runs(opener, url: str, scene_id: int, total: int) -> list[dict]:
    runs: list[dict] = []
    while len(runs) < total:
        chunk = min(BULK_CREATE_CHUNK, total - len(runs))
        status, payload = request(
            opener, f"{url}/api/scenes/{scene_id}/instances", "POST",
            {"name": f"负载 {len(runs) + 1}", "mode": "Independent", "persist": False, "count": chunk})
        if status != 201 or not payload:
            print(f"批量创建失败：HTTP {status}（已建 {len(runs)} 个）")
            break
        instances = payload if isinstance(payload, list) else [payload]
        run_ids = [item["runId"] for item in instances]
        for offset in range(0, len(run_ids), BULK_ACTION_CHUNK):
            part = run_ids[offset:offset + BULK_ACTION_CHUNK]
            status, results = request(opener, f"{url}/api/runs/batch/activate", "POST", {"runIds": part})
            if status != 200 or not isinstance(results, list):
                print(f"批量激活失败：HTTP {status}")
                return runs
            for item in results:
                if item.get("ok") and item.get("port") and item.get("unitId"):
                    runs.append({"runId": item["runId"], "port": item["port"], "unitId": item["unitId"]})
                else:
                    print(f"激活失败 {item.get('runId')}: {item.get('error')}")
    return runs


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--url", default="http://127.0.0.1:8080")
    parser.add_argument("--user", default="admin")
    parser.add_argument("--runs", type=int, default=10)
    parser.add_argument("--seconds", type=int, default=20)
    parser.add_argument("--interval", type=float, default=1.0)
    parser.add_argument("--scene", type=int, default=0, help="场景 Id；0 表示自动用第一个可见场景")
    parser.add_argument("--pid", type=int, default=0, help="Host 进程号：给出时采样 CPU 与 RSS")
    args = parser.parse_args()
    if not (1 <= args.runs <= 2000 and 1 <= args.seconds <= 600):
        parser.error("runs 取 1-2000，seconds 取 1-600")

    password = os.environ.get("SIMYARD_PASSWORD") or getpass.getpass("登录密码：")
    cookie = http.cookiejar.CookieJar()
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), urllib.request.HTTPCookieProcessor(cookie))
    status, _ = request(opener, args.url + "/api/auth/login", "POST", {"userName": args.user, "password": password})
    if status != 200:
        print("登录失败", status)
        return 1

    scene_id = args.scene
    if scene_id == 0:
        _, scenes = request(opener, args.url + "/api/scenes")
        if not scenes:
            print("没有可见场景，先建一个场景")
            return 1
        scene_id = scenes[0]["id"]

    started_creating = time.monotonic()
    runs = create_runs(opener, args.url, scene_id, args.runs)
    print(f"已开 {len(runs)} 个实例（要求 {args.runs}，建并激活用时 {time.monotonic() - started_creating:.1f}s），"
          f"开始 {args.seconds} 秒轮询，每实例每 {args.interval}s 一次")

    errors = 0
    reads = 0
    latencies_ms: list[float] = []
    lock = threading.Lock()
    stop_at = time.monotonic() + args.seconds

    def worker(run):
        nonlocal errors, reads
        client = ModbusClient("127.0.0.1", run["port"], run["unitId"])
        local_latencies: list[float] = []
        local_reads = 0
        local_errors = 0
        try:
            while time.monotonic() < stop_at:
                begin = time.perf_counter()
                try:
                    client.read()
                    local_latencies.append((time.perf_counter() - begin) * 1000.0)
                    local_reads += 1
                except OSError:
                    client.close()
                    local_errors += 1
                remaining = stop_at - time.monotonic()
                if remaining > 0:
                    time.sleep(min(args.interval, remaining))
        finally:
            client.close()
            with lock:
                reads += local_reads
                errors += local_errors
                latencies_ms.extend(local_latencies)

    cpu_start = None
    if args.pid:
        usage = process_usage(args.pid)
        cpu_start = usage[0] if usage else None
    rss_peak = 0.0
    sampling = threading.Event()

    def sampler():
        nonlocal rss_peak
        while not sampling.wait(1.0):
            if args.pid:
                rss_peak = max(rss_peak, process_rss_mb(args.pid))

    sample_thread = threading.Thread(target=sampler, daemon=True)
    sample_thread.start()

    # 先取一次指标清零窗口，跑完再取：得到本轮运行期间的调度指标（需管理员账号）。
    request(opener, args.url + "/api/admin/metrics")

    threads = [threading.Thread(target=worker, args=(run,), daemon=True) for run in runs]
    for thread in threads:
        thread.start()
    for thread in threads:
        thread.join()
    sampling.set()

    _, metrics = request(opener, args.url + "/api/admin/metrics")

    for offset in range(0, len(runs), BULK_ACTION_CHUNK):
        part = [run["runId"] for run in runs[offset:offset + BULK_ACTION_CHUNK]]
        request(opener, f"{args.url}/api/runs/batch/stop", "POST", {"runIds": part})

    latencies_ms.sort()
    total = reads + errors
    error_rate = (errors / total * 100.0) if total else 0.0
    ports = len({run["port"] for run in runs})
    units = len({run["unitId"] for run in runs})
    print(f"完成：{len(runs)} 个实例（{ports} 个端口、{units} 个站号），"
          f"{reads} 次成功 / {errors} 次失败（错误率 {error_rate:.2f}%），用时 {args.seconds} 秒")
    if latencies_ms:
        print(f"Modbus 读取延迟 ms：P50={percentile(latencies_ms, 0.50):.2f} "
              f"P95={percentile(latencies_ms, 0.95):.2f} P99={percentile(latencies_ms, 0.99):.2f} "
              f"max={latencies_ms[-1]:.2f}")
    if args.pid:
        usage = process_usage(args.pid)
        cpu = (usage[0] - cpu_start) if (usage and cpu_start is not None) else 0.0
        print(f"Host 进程 pid={args.pid}：平均 CPU {cpu / args.seconds * 100:.1f}%"
              f"（{os.cpu_count()} 核机器），RSS 峰值 {rss_peak:.1f} MB")
    if isinstance(metrics, dict):
        window = max(0.001, metrics.get("seconds", 1))
        steps = metrics.get("steps", 0)
        wakes = metrics.get("wakes", 0)
        print(f"调度：{steps / window:.0f} 步/秒，每步均值 {metrics.get('meanStepMicroseconds', 0):.1f} us；"
              f"唤醒 {wakes / window:.1f} 次/秒；tick 抖动均值 {metrics.get('meanJitterMilliseconds', 0):.1f} ms"
              f"（样本 {metrics.get('jitterSamples', 0)}）；历史占用 {metrics.get('historyMegabytes', 0)} MB")
    return 0 if errors == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
