"""MQTT 遥测订阅与命令下发示例：订阅设备遥测，超限时给风机下发命令。

用法：
    pip install paho-mqtt==2.1.0
    python telemetry_dashboard.py --url http://127.0.0.1:8080 --user student1 --run-id '从实例页复制的实例 ID'

脚本登录本机仿真服务，取实例的连接信息（Broker 地址、端口、凭据与主题前缀），
再按接线单给出的遥测 / 命令主题订阅与发布。口令在终端输入，不回显、不落盘。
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

import paho.mqtt.client as mqtt

# 教学示例的默认阈值；不同课程的阈值不同，举一反三即可。
LIMIT_C = 30.0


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


def topics_of(wiring):
    """从接线单提取每台设备的遥测主题与命令主题。

    接线单按点位列出；多台设备可能共用主题（同一站号下按设备区分），这里去重。
    命令主题只出现在可写点位上，传感器没有。
    """
    telemetry = {}
    command = {}
    for row in wiring["rows"]:
        for mapping in row["mqtt"]:
            device = mapping["deviceId"]
            telemetry.setdefault(device, mapping["telemetryTopic"])
            if mapping["commandTopic"]:
                command.setdefault(device, mapping["commandTopic"])
    return telemetry, command


def parse_telemetry(payload):
    """解析遥测报文；结构见 docs/01-需求规格.md §7.5。"""
    data = json.loads(payload)
    tags = data.get("tags")
    if not isinstance(tags, dict):
        raise ValueError("遥测报文缺少 tags 字段")
    return data.get("ts"), tags, data.get("quality") or {}


def decide_fan(tags, quality, limit_c):
    """按温湿度读数决定风机命令；返回 {"tags": {...}} 或 None。

    温度质量不是正常时不做判断——断线、未就绪的读数不可信。
    """
    temperature = tags.get("temperature")
    if temperature is None or quality.get("temperature", "good") != "good":
        return None
    if temperature >= limit_c:
        return {"tags": {"run": 1, "speedSetpoint": 80}}
    return {"tags": {"run": 0}}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--url", default="http://127.0.0.1:8080", help="本机实验服务器")
    parser.add_argument("--user", required=True, help="实例归属者的登录名")
    parser.add_argument("--run-id", required=True, help="实例页显示的实例 ID")
    parser.add_argument("--limit", type=float, default=LIMIT_C, help="温度超限阈值（℃）")
    parser.add_argument("--seconds", type=int, default=60, help="订阅持续秒数（1～3600）")
    parser.add_argument("--send-command", action="store_true", help="超限时真的向 command 主题发命令")
    args = parser.parse_args()
    url = args.url.rstrip("/")
    uri = urllib.parse.urlsplit(url)
    if uri.scheme != "http" or uri.hostname != "127.0.0.1" or not uri.port or (
        uri.username or uri.password or uri.path or uri.query or uri.fragment
    ):
        parser.error("--url 必须是 http://127.0.0.1:端口")
    if not re.fullmatch(r"[a-zA-Z0-9_-]{1,80}", args.run_id) or not 1 <= args.seconds <= 3600:
        parser.error("实例 ID 或订阅时长无效")

    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect(),
                                         urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
    def api(method, path, body=None):
        return request_api(opener, url, method, path, body)

    api("POST", "/api/auth/login", {"userName": args.user, "password": getpass.getpass("登录密码：")})
    run = f"/api/runs/{args.run_id}"
    info = api("GET", run + "/connection-info")
    wiring = api("GET", run + "/wiring")
    if not wiring.get("rows"):
        raise ValueError("此接线单没有点位，先确认实例已由场景展开")
    telemetry_topics, command_topics = topics_of(wiring)
    if not telemetry_topics:
        raise ValueError("此接线单没有 MQTT 绑定，请确认场景里配置了设备")
    if info.get("mqttHost") != "127.0.0.1" or not info.get("mqttPort"):
        raise ValueError("连接信息缺少 MQTT 地址")
    if not info.get("mqttUserName") or not info.get("mqttPassword"):
        raise ValueError("连接信息缺少 MQTT 凭据")
    prefix = info["mqttTopicPrefix"]
    for topic in list(telemetry_topics.values()) + list(command_topics.values()):
        if not topic.startswith(prefix + "/"):
            raise ValueError(f"接线单主题不在实例前缀内：{topic}")

    print(f"Broker {info['mqttHost']}:{info['mqttPort']} · 主题前缀 {prefix}")
    for device in sorted(telemetry_topics):
        print(f"  {device}: 遥测 {telemetry_topics[device]}"
              + (f" · 命令 {command_topics[device]}" if device in command_topics else ""))

    # paho-mqtt 2.x 的写法：VERSION2 回调带 properties 参数；1.x 请改用 mqtt.Client() 与旧回调签名。
    client = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2,
                         client_id=f"dashboard-{args.run_id}-{args.user}"[:23], protocol=mqtt.MQTTv311)
    client.username_pw_set(info["mqttUserName"], info["mqttPassword"])

    state = {"connected": False, "last_fan": None}

    def on_connect(_client, _userdata, _flags, reason_code, _properties=None):
        if reason_code.is_failure:
            print(f"连接被拒绝：{reason_code}")
            return
        state["connected"] = True
        for topic in sorted(telemetry_topics.values()):
            client.subscribe(topic, qos=0)
        print("已连接，已订阅遥测")

    def on_message(_client, _userdata, message):
        try:
            ts, tags, quality = parse_telemetry(message.payload.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError, ValueError) as exc:
            print(f"[{message.topic}] 无法解析：{exc}")
            return
        device = next((d for d, t in telemetry_topics.items() if t == message.topic), message.topic)
        print(f"[{device}] {ts} {json.dumps(tags, ensure_ascii=False)}"
              + (f" quality={quality}" if quality else ""))
        if args.send_command and "temperature" in tags:
            decision = decide_fan(tags, quality, args.limit)
            if decision is not None and command_topics:
                # 命令只作用于收到它的那台设备：发给谁，就用谁的命令主题。
                target = command_topics.get(device) or command_topics.get("fan")
                if target and state["last_fan"] != decision:
                    client.publish(target, json.dumps(decision), qos=1)
                    state["last_fan"] = decision
                    print(f"  -> 命令 {target} {json.dumps(decision)}")

    client.on_connect = on_connect
    client.on_message = on_message
    client.connect(info["mqttHost"], int(info["mqttPort"]), 30)
    client.loop_start()
    try:
        deadline = time.monotonic() + args.seconds
        while time.monotonic() < deadline:
            time.sleep(0.5)
    except KeyboardInterrupt:
        pass
    finally:
        client.loop_stop()
        client.disconnect()
        api("POST", "/api/auth/logout")


if __name__ == "__main__":
    try:
        main()
    except (RuntimeError, ValueError, OSError) as exc:
        raise SystemExit(str(exc)) from None
