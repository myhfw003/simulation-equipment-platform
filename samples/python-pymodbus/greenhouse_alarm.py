"""温室超温与停测报警示例：只看接线单与线上寄存器，自己判断超温、停测与恢复。

流程：登录 → 读本实例的接线单 →（可选）激活 Modbus → 轮询保持寄存器窗口 →
按质量验收数 → 终端打印 overheat / offline / recovery 事件。

场景要求：实例里要有至少一台温度探头或温湿度变送器，且场景给了它质量点
（温度探头的 exposeQualityPoint 设为 1，或温湿度变送器带质量镜像点）。
本示例不向服务端提交判断结果（观察上报接口已随课次摘除），只做本机判定。
"""
import argparse
import getpass
import http.cookiejar
import json
import re
import time
import urllib.error
import urllib.parse
import urllib.request

from pymodbus.client import ModbusTcpClient

# 35℃ 只属于这个教学示例，平台不以此限制其他设备或课程。
LIMIT_C = 35.0

UNDEFINED_OFFLINE = 0x8000
UNDEFINED_HOT = 0x4000


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


def request_api(opener, url, method, path, body=None):
    data = None if body is None else json.dumps(body).encode("utf-8")
    req = urllib.request.Request(url + path, data=data, method=method)
    if data is not None:
        req.add_header("Content-Type", "application/json")
    try:
        with opener.open(req, timeout=5) as response:
            payload = response.read()
            return json.loads(payload) if payload else None
    except urllib.error.HTTPError as exc:
        raise RuntimeError(f"{method} {path}：HTTP {exc.code}") from None


def _raw_to_engineering(row, bind, raw):
    if bind["byteOrder"] in {"BADC", "DCBA"}:
        raw = (raw >> 8) | ((raw & 0xff) << 8)
    if row["dataType"] == "Int16" and raw >= 0x8000:
        raw -= 0x10000
    return raw * bind["scale"] + bind["valueOffset"]


def infer_observations(points, states, threshold=LIMIT_C):
    """按质量码推进每支探头的状态机，返回本次新出现的事件。

    points: {(device, field): (pointId, value)}；需要同一设备的 temperature 与 quality 两条。
    states: 跨轮保存的 {pointId: (was_offline, was_hot)}。
    质量码 0 正常、1 停测（offline）、2 未就绪（quality）。
    """
    events = []
    for (device, field), (point, value) in points.items():
        if field != "temperature":
            continue
        quality = points.get((device, "quality"), ("", 0))[1]
        if quality not in (0, 1, 2):
            raise ValueError(f"{point} 的质量码未知")
        # 未就绪不等于故障，也不应把一次已经确认的停测误判成恢复。
        was_offline, was_hot = states.get(point, (False, False))
        if quality == 1 and not was_offline:
            events.append(("offline", point))
        if quality == 0 and was_offline:
            events.append(("recovery", point))
        hot = value >= threshold if quality == 0 else was_hot
        if quality == 0 and hot and not was_hot:
            events.append(("overheat", point))
        states[point] = (was_offline if quality == 2 else quality == 1, hot)
    return events


def collect_points(rows):
    """从接线单挑出带质量点的温度探头；返回 {(device, field): (row, binding)} 与站号。

    规则：tagName 为 temperature 的每个设备都必须恰好有一条单字保持寄存器映射，
    并且同一设备还要有一条同类的 quality 映射；缺少质量点直接报错，不靠猜。
    """
    temperatures = {}
    qualities = {}
    for row in rows:
        if row["tagName"] not in {"temperature", "quality"}:
            continue
        mappings = row["modbus"]
        if len(mappings) != 1:
            continue
        bind = mappings[0]
        if bind["wordCount"] != 1 or bind["area"] != "HoldingRegister":
            raise ValueError(f"示例只解码单字保持寄存器：{row['pointId']}")
        if bind["byteOrder"] not in {"ABCD", "BADC", "CDAB", "DCBA"}:
            raise ValueError(f"点位 {row['pointId']} 的字节序未知")
        if row["dataType"] not in {"Int16", "UInt16"}:
            raise ValueError(f"示例不支持此点位类型：{row['pointId']}")
        if row["tagName"] == "temperature":
            temperatures[row["deviceId"]] = (row, bind)
        else:
            qualities[row["deviceId"]] = (row, bind)
    if not temperatures:
        raise ValueError("接线单里没有带质量点的温度探头，请检查场景配置")
    points = {}
    for device, (row, bind) in temperatures.items():
        if device not in qualities:
            raise ValueError(f"设备 {device} 的接线单缺少质量点，请在场景里打开温度探头的「质量寄存器」")
        points[(device, "temperature")] = (row, bind)
        points[(device, "quality")] = qualities[device]
    units = {bind["unitId"] for _, bind in points.values()}
    if len(units) != 1:
        raise ValueError("本示例只处理一个站号内的温度点")
    return points, next(iter(units))


def read_points(client, rows):
    """一次读相邻保持寄存器窗口，防止把不同采样轮的质量和温度拼在一起。"""
    points, unit = collect_points(rows)
    offsets = [bind["offset"] for _, bind in points.values()]
    if max(offsets) - min(offsets) >= 125:
        raise ValueError("本示例只处理一个站号内的连续寄存器窗口")
    covered = {bind["offset"] for row in rows for bind in row["modbus"]
               if bind["area"] == "HoldingRegister" and bind["unitId"] == unit}
    low, high = min(offsets), max(offsets)
    if not all(offset in covered for offset in range(low, high + 1)):
        raise ValueError("温度与质量点之间的寄存器未全部登记，需按点表分组读取")
    result = client.read_holding_registers(low, count=high - low + 1, device_id=unit)
    if result.isError() or len(result.registers) != high - low + 1:
        raise RuntimeError("寄存器读取失败，不能推断任何探头的实际状态")
    values = {}
    for key, (row, bind) in points.items():
        raw = result.registers[bind["offset"] - low]
        values[key] = (row["pointId"], _raw_to_engineering(row, bind, raw))
    return values


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--url", default="http://127.0.0.1:8080", help="本机仿真服务地址")
    parser.add_argument("--user", required=True, help="实例归属者或共享参与者的登录名")
    parser.add_argument("--run-id", required=True, help="实例页显示的实例 ID（如 run-abcd1234）")
    parser.add_argument("--activate", action="store_true", help="先激活 Modbus（绑定本机来源 IP）")
    parser.add_argument("--seconds", type=int, default=100, help="采集持续秒数（1～600）")
    parser.add_argument("--limit", type=float, default=LIMIT_C, help="超温阈值（℃）")
    args = parser.parse_args()
    url = args.url.rstrip("/")
    uri = urllib.parse.urlsplit(url)
    if uri.scheme != "http" or uri.hostname != "127.0.0.1" or not uri.port or (
        uri.username or uri.password or uri.path or uri.query or uri.fragment
    ):
        parser.error("--url 必须是 http://127.0.0.1:端口")
    if not re.fullmatch(r"[a-zA-Z0-9_-]{1,80}", args.run_id) or not 1 <= args.seconds <= 600:
        parser.error("实例 ID 或采集时长无效")
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect(),
                                         urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))

    def api(method, path, body=None):
        return request_api(opener, url, method, path, body)

    api("POST", "/api/auth/login", {"userName": args.user, "password": getpass.getpass("账号密码：")})
    run = f"/api/runs/{args.run_id}"
    sheet = api("GET", run + "/wiring")
    if not any(row["tagName"] == "quality" and row["modbus"] for row in sheet["rows"]):
        raise ValueError("此实例的接线单没有质量点，请在场景里打开温度探头的「质量寄存器」后再展开")
    if args.activate:
        api("POST", run + "/activate")
    info = api("GET", run + "/connection-info")
    if info["host"] != "127.0.0.1" or not 1 <= info["port"] <= 65535:
        raise ValueError("Modbus 尚未在本机激活，请先在实例页激活，或加 --activate")
    client = ModbusTcpClient(info["host"], port=info["port"], timeout=2)
    try:
        if not client.connect():
            raise RuntimeError("无法接入本机 Modbus 实例")
        states = {}
        until = time.monotonic() + args.seconds
        while time.monotonic() < until:
            for kind, tag in infer_observations(read_points(client, sheet["rows"]), states, args.limit):
                print(f"{kind}: {tag}", flush=True)
            time.sleep(0.5)
    finally:
        client.close()


if __name__ == "__main__":
    try:
        main()
    except (RuntimeError, ValueError, OSError) as exc:
        raise SystemExit(str(exc)) from None
