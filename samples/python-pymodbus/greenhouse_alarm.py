"""温室升温实训：独立 Modbus 采集程序，只从接线单和线上寄存器取证。"""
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
            return json.loads(response.read())
    except urllib.error.HTTPError as exc:
        raise RuntimeError(f"{method} {path}：HTTP {exc.code}") from None


def read_points(client, rows):
    """一次读相邻保持寄存器，防止把不同采样轮的质量和温度拼在一起。"""
    points = {}
    for row in rows:
        if row["tagName"] not in {"temperature", "quality"}:
            continue
        mappings = row["modbus"]
        if len(mappings) != 1:
            raise ValueError(f"点位 {row['pointId']} 需要唯一的 Modbus 映射")
        bind = mappings[0]
        if bind["wordCount"] != 1 or bind["area"] != "HoldingRegister":
            raise ValueError(f"示例只解码单字保持寄存器：{row['pointId']}")
        if bind["byteOrder"] not in {"ABCD", "BADC", "CDAB", "DCBA"}:
            raise ValueError(f"点位 {row['pointId']} 的字节序未知")
        if row["dataType"] not in {"Int16", "UInt16"}:
            raise ValueError(f"示例不支持此点位类型：{row['pointId']}")
        points[(row["deviceId"], row["tagName"])] = row, bind
    units = {bind["unitId"] for _, bind in points.values()}
    offsets = [bind["offset"] for _, bind in points.values()]
    if len(units) != 1 or not offsets or max(offsets) - min(offsets) >= 125:
        raise ValueError("本示例只处理一个 Unit ID 内的连续寄存器窗口")
    # 只读取点表登记的区间。在窗口有空洞时用多个读取段，不读未映射位置。
    covered = {bind["offset"] for row in rows for bind in row["modbus"]
               if bind["area"] == "HoldingRegister" and bind["unitId"] in units}
    low, high = min(offsets), max(offsets)
    if not all(offset in covered for offset in range(low, high + 1)):
        raise ValueError("温度与质量点之间的寄存器未全部登记，需按点表分组读取")
    result = client.read_holding_registers(low, count=high - low + 1, device_id=next(iter(units)))
    if result.isError() or len(result.registers) != high - low + 1:
        raise RuntimeError("寄存器读取失败，不能推断任何探头的实际状态")
    values = {}
    for key, (row, bind) in points.items():
        raw = result.registers[bind["offset"] - low]
        if bind["byteOrder"] in {"BADC", "DCBA"}:
            raw = (raw >> 8) | ((raw & 0xff) << 8)
        if row["dataType"] == "Int16" and raw >= 0x8000:
            raw -= 0x10000
        values[key] = (row["pointId"], raw * bind["scale"] + bind["valueOffset"])
    return values


def infer_observations(points, states, threshold=LIMIT_C):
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


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--url", default="http://127.0.0.1:8080", help="本机实验服务器")
    parser.add_argument("--user", required=True, help="领取过此实验的学生登录名")
    parser.add_argument("--run-id", required=True, help="学生工作台显示的实例 ID")
    parser.add_argument("--activate", action="store_true", help="立即激活并开始仿真时钟")
    parser.add_argument("--seconds", type=int, default=100, help="采集持续秒数（1～600）")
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

    api("POST", "/api/auth/login", {"userName": args.user, "password": getpass.getpass("学生密码：")})
    run = f"/api/runs/{args.run_id}"
    sheet = api("GET", run + "/wiring")
    # 课型以服务端登记的实验类型为准：点表里有没有 quality 点只说明接线，
    # 自定义模板同样可以带 quality 点，靠它猜课型会误判。
    lesson_id = sheet.get("lessonId")
    if lesson_id is None:
        raise ValueError("此实例不是课次领取所得，请领取「温室升温」实验后再运行本示例")
    experiment = api("GET", f"/api/lessons/{lesson_id}/experiment")
    if experiment.get("experimentKind") != "heat":
        raise ValueError(f"此课次的实验类型是 {experiment.get('experimentKind')!r}，本示例只处理 heat")
    if not any(row["tagName"] == "quality" and row["modbus"] for row in sheet["rows"]):
        raise ValueError("此接线单没有温感质量点，无法判断停测，请检查接线单")
    if args.activate:
        api("POST", run + "/activate")
    info = api("GET", run + "/connection-info")
    if info["host"] != "127.0.0.1" or not 1 <= info["port"] <= 65535:
        raise ValueError("Modbus 尚未在本机激活，请先在学生工作台激活")
    client = ModbusTcpClient(info["host"], port=info["port"], timeout=2)
    try:
        if not client.connect():
            raise RuntimeError("无法接入本机 Modbus 实例")
        states = {}
        until = time.monotonic() + args.seconds
        while time.monotonic() < until:
            for kind, tag in infer_observations(read_points(client, sheet["rows"]), states):
                api("POST", run + "/experiment/observations", {"kind": kind, "tagId": tag})
                print(f"{kind}: {tag}", flush=True)
            time.sleep(0.5)
    finally:
        client.close()


if __name__ == "__main__":
    try:
        main()
    except (RuntimeError, ValueError, OSError) as exc:
        raise SystemExit(str(exc)) from None
