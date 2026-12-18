"""MQTT 示例的解析与决策规则；不访问任何网络服务。"""
import unittest

from telemetry_dashboard import decide_fan, parse_telemetry, topics_of


class TopicsOfWiring(unittest.TestCase):
    def test_groups_topics_by_device_and_ignores_sensor_commands(self):
        wiring = {"rows": [
            {"mqtt": [{"deviceId": "th", "telemetryTopic": "sim/run-1/g1/th/telemetry",
                       "commandTopic": None}]},
            {"mqtt": [{"deviceId": "fan", "telemetryTopic": "sim/run-1/g1/fan/telemetry",
                       "commandTopic": "sim/run-1/g1/fan/command"}]},
            {"mqtt": [{"deviceId": "fan", "telemetryTopic": "sim/run-1/g1/fan/telemetry",
                       "commandTopic": "sim/run-1/g1/fan/command"}]},
        ]}
        telemetry, command = topics_of(wiring)
        self.assertEqual(telemetry, {
            "th": "sim/run-1/g1/th/telemetry",
            "fan": "sim/run-1/g1/fan/telemetry",
        })
        self.assertEqual(command, {"fan": "sim/run-1/g1/fan/command"})


class ParseTelemetry(unittest.TestCase):
    def test_reads_ts_tags_and_optional_quality(self):
        ts, tags, quality = parse_telemetry(
            '{"ts":"2026-12-14T08:00:00.000Z","tags":{"temperature":25.3},"quality":{"temperature":"bad"}}')
        self.assertEqual(ts, "2026-12-14T08:00:00.000Z")
        self.assertEqual(tags, {"temperature": 25.3})
        self.assertEqual(quality, {"temperature": "bad"})

    def test_missing_tags_is_an_error(self):
        with self.assertRaises(ValueError):
            parse_telemetry('{"ts":"2026-12-14T08:00:00.000Z"}')


class DecideFan(unittest.TestCase):
    def test_over_limit_starts_fan_at_reduced_speed(self):
        self.assertEqual(decide_fan({"temperature": 30.5}, {}, 30.0),
                         {"tags": {"run": 1, "speedSetpoint": 80}})

    def test_below_limit_stops_fan(self):
        self.assertEqual(decide_fan({"temperature": 28.0}, {}, 30.0), {"tags": {"run": 0}})

    def test_bad_quality_is_not_acted_on(self):
        self.assertIsNone(decide_fan({"temperature": 35.0}, {"temperature": "bad"}, 30.0))
        self.assertIsNone(decide_fan({"temperature": 35.0}, {"temperature": "uncertain"}, 30.0))

    def test_no_temperature_means_no_decision(self):
        self.assertIsNone(decide_fan({"humidity": 60.0}, {}, 30.0))


if __name__ == "__main__":
    unittest.main()
