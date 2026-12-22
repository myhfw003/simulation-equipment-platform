"""温室超温与停测示例的判定与接线单解析规则；不访问任何网络服务。"""
import unittest
from types import SimpleNamespace

from greenhouse_alarm import collect_points, infer_observations, read_points


def _row(device, tag, data_type, offset, *, unit=7, scale=0.1, value_offset=0, byte_order="ABCD"):
    return {
        "deviceId": device,
        "tagName": tag,
        "pointId": f"{device}.{tag}",
        "dataType": data_type,
        "modbus": [{
            "area": "HoldingRegister", "unitId": unit, "offset": offset,
            "wordCount": 1, "scale": scale, "valueOffset": value_offset, "byteOrder": byte_order,
        }],
    }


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
            _row("probe", "temperature", "Int16", 4, scale=0.1, value_offset=1, byte_order="BADC"),
            _row("probe", "quality", "UInt16", 5, scale=1),
        ]

        class Probe:
            def read_holding_registers(self, offset, *, count, device_id):
                if (offset, count, device_id) != (4, 2, 7):
                    raise AssertionError("忽略了接线单的点位配置")
                return SimpleNamespace(registers=[0xF6FF, 2], isError=lambda: False)

        self.assertEqual(
            read_points(Probe(), rows),
            {("probe", "temperature"): ("probe.temperature", 0), ("probe", "quality"): ("probe.quality", 2)})

    def test_missing_quality_point_is_reported(self):
        rows = [_row("probe", "temperature", "Int16", 0)]
        with self.assertRaises(ValueError):
            collect_points(rows)

    def test_unmapped_quality_row_does_not_count(self):
        temperature = _row("probe", "temperature", "Int16", 0)
        quality = _row("probe", "quality", "UInt16", 1)
        quality["modbus"] = []
        with self.assertRaises(ValueError):
            collect_points([temperature, quality])


if __name__ == "__main__":
    unittest.main()
