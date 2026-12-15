"""温室升温采集示例的判定规则；不访问任何网络服务。"""
import unittest
from types import SimpleNamespace

from greenhouse_alarm import infer_observations, read_points


class ScenarioTransitions(unittest.TestCase):
    def test_warm_value_from_offline_probe_does_not_trigger_heat(self):
        states = {}
        expected = [
            (31, 2, []),
            (31, 0, []),
            (37, 1, [("offline", "probe.temperature")]),
            (37, 1, []),
            (37, 2, []),
            (34.9, 0, [("recovery", "probe.temperature")]),
            (35, 0, [("overheat", "probe.temperature")]),
            (36, 0, []),
        ]
        for value, quality, events in expected:
            points = {
                ("probe", "temperature"): ("probe.temperature", value),
                ("probe", "quality"): ("probe.quality", quality),
            }
            self.assertEqual(infer_observations(points, states), events)

    def test_read_uses_declared_address_scaling_and_byte_order(self):
        rows = [
            {
                "deviceId": "probe",
                "tagName": "temperature",
                "pointId": "probe.temperature",
                "dataType": "Int16",
                "modbus": [{
                    "area": "HoldingRegister", "unitId": 7, "offset": 4,
                    "wordCount": 1, "scale": 0.1, "valueOffset": 1, "byteOrder": "BADC",
                }],
            }
        ]

        class Probe:
            def read_holding_registers(self, offset, *, count, device_id):
                if (offset, count, device_id) != (4, 1, 7):
                    raise AssertionError("忽略了接线单的点位配置")
                return SimpleNamespace(registers=[0xF6FF], isError=lambda: False)

        self.assertEqual(read_points(Probe(), rows), {("probe", "temperature"): ("probe.temperature", 0)})


if __name__ == "__main__":
    unittest.main()
