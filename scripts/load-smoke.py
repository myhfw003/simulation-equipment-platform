"""本机整班负载冒烟：同时开 N 个实例，各自激活 Modbus 端口并连续轮询，记录失败数与耗时。

只连本机回环的 Host；不碰其他实例，结束时停掉自己开的实例。
用法：
    python3 scripts/load-smoke.py --url http://127.0.0.1:8080 --user admin --runs 20 --seconds 30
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


def request(opener, url, method="GET", body=None):
    data = None if body is None else json.dumps(body).encode("utf-8")
    req = urllib.request.Request(url, data=data, method=method)
    if data is not None:
        req.add_header("Content-Type", "application/json")
    try:
        with opener.open(req, timeout=15) as response:
            payload = response.read()
            return response.status, (json.loads(payload) if payload else None)
    except urllib.error.HTTPError as exc:
        return exc.code, None


def modbus_read(host: str, port: int, unit: int, start: int, count: int) -> int:
    """发一帧功能码 03，读到 count 个寄存器才算成功；失败抛异常。"""
    with socket.create_connection((host, port), timeout=3) as sock:
        sock.settimeout(3)
        # MBAP 头 7 字节：事务号(2) 协议号(2)=0 长度(2)=站号+PDU 字节数 站号(1)；PDU：03 起始(2) 数量(2)
        frame = struct.pack(">HHHBBHH", 1, 0, 6, unit, 3, start, count)
        sock.sendall(frame)
        head = b""
        while len(head) < 7:
            chunk = sock.recv(7 - len(head))
            if not chunk:
                raise OSError("响应过短")
            head += chunk
        length = struct.unpack(">H", head[4:6])[0]  # 站号 + PDU 的字节数
        pdu = head[7:]
        while len(pdu) < length - 1:
            chunk = sock.recv(length - 1 - len(pdu))
            if not chunk:
                raise OSError("响应不完整")
            pdu += chunk
        if len(pdu) < 2 or pdu[0] != 3 or pdu[1] != count * 2:
            raise OSError(f"异常响应 {pdu.hex()}")
        return count


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--url", default="http://127.0.0.1:8080")
    parser.add_argument("--user", default="admin")
    parser.add_argument("--runs", type=int, default=10)
    parser.add_argument("--seconds", type=int, default=20)
    parser.add_argument("--interval", type=float, default=1.0)
    parser.add_argument("--scene", type=int, default=0, help="场景 Id；0 表示自动用第一个可见场景")
    args = parser.parse_args()
    if not (1 <= args.runs <= 100 and 1 <= args.seconds <= 600):
        parser.error("runs 取 1-100，seconds 取 1-600")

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

    runs: list[dict] = []
    for i in range(args.runs):
        status, instance = request(opener, f"{args.url}/api/scenes/{scene_id}/instances", "POST",
                                   {"name": f"负载 {i + 1}", "mode": "Independent", "persist": False})
        if status != 201:
            print(f"第 {i + 1} 个实例创建失败：HTTP {status}")
            break
        status, info = request(opener, f"{args.url}/api/runs/{instance['runId']}/activate", "POST")
        if status != 200 or not info or "port" not in info:
            print(f"第 {i + 1} 个实例激活失败：HTTP {status} {info}")
            break
        runs.append({"runId": instance["runId"], "port": info["port"]})
    print(f"已开 {len(runs)} 个实例，开始 {args.seconds} 秒轮询")

    errors = 0
    reads = 0
    lock = threading.Lock()
    stop_at = time.monotonic() + args.seconds

    def worker(run):
        nonlocal errors, reads
        while time.monotonic() < stop_at:
            try:
                modbus_read("127.0.0.1", run["port"], 1, 0, 2)
                with lock:
                    reads += 1
            except OSError:
                with lock:
                    errors += 1
            time.sleep(args.interval)

    threads = [threading.Thread(target=worker, args=(run,), daemon=True) for run in runs]
    for thread in threads:
        thread.start()
    for thread in threads:
        thread.join()

    for run in runs:
        request(opener, f"{args.url}/api/runs/{run['runId']}/stop", "POST")
    print(f"完成：已开 {len(runs)} 个实例（要求 {args.runs}），{reads} 次成功读取，{errors} 次失败，用时 {args.seconds} 秒")
    return 0 if errors == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
