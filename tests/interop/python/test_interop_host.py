"""不启动进程、不接触网络的互操作入口回归。"""

import os
import socket
import unittest
from unittest.mock import Mock, patch

from interop_host import Simulator, simulation
from interop_mbpoll import parse_values, read_timed_out, run_checks as run_mbpoll
from interop_pymodbus import run_checks as run_pymodbus
from interop_pymodbus import NoReplyTimeout, raw_request


class InteropSafetyTests(unittest.TestCase):
    def setUp(self):
        self.child = Mock(pid=12)
        self.child.poll.return_value = None
        self.simulator = Simulator(self.child, "abc", b"SIMYARD_READY abc 12 45000")

    def test_wrong_child_or_missing_readiness(self):
        for msg in (b"", b"SIMYARD_READY xyz 12 45000", b"SIMYARD_READY abc 13 45000",
                    b"SIMYARD_READY abc 12 0", b"SIMYARD_READY abc 12 65536"):
            with self.subTest(msg=msg), self.assertRaises(RuntimeError):
                Simulator(self.child, "abc", msg)

    def test_external_overrides_fail_before_build(self):
        for key in ("SIMYARD_PORT", "SIMYARD_PROJECT"):
            with patch.dict(os.environ, {key: "invalid"}), patch("subprocess.run") as build:
                with self.assertRaises(RuntimeError), simulation():
                    self.fail("外部配置不能启动仿真")
                build.assert_not_called()

    def test_live_process_and_valid_sample_required_for_writes(self):
        with self.assertRaises(RuntimeError):
            self.simulator.port(write=True)
        for values in ([], [0, 0, 0, 0], [250, 600, 101, 0]):
            with self.assertRaises(RuntimeError):
                self.simulator.confirm_sample(values)
        self.simulator.confirm_sample([250, 600, 100, 0])
        self.assertEqual(self.simulator.port(write=True), 45000)
        self.child.poll.return_value = 0
        with self.assertRaises(RuntimeError):
            self.simulator.port(write=True)

    def test_mbpoll_samples_must_be_complete_and_in_order(self):
        self.assertEqual(parse_values("[0]: 250\n[1]: 600", 0, 2), [250, 600])
        for output in ("", "[0]: 250", "[1]: 250\n[0]: 600"):
            with self.assertRaises(RuntimeError):
                parse_values(output, 0, 2)

    def test_mbpoll_timeout_is_not_an_option_or_a_connection_failure(self):
        self.assertTrue(read_timed_out("Read failed: Connection timed out"))
        for message in ("timeout: 2 s", "Connect failed: Connection timed out", "Connection reset", ""):
            self.assertFalse(read_timed_out(message))

    @patch("subprocess.run")
    def test_bad_first_read_stops_both_clients_without_writes(self, poll):
        poll.return_value.stdout = ""
        with self.assertRaises(RuntimeError):
            run_mbpoll(self.simulator)
        poll.assert_called_once()
        self.assertEqual(poll.call_args.args[0][-2:], ["-c", "4"])

        client = Mock()
        result = client.read_holding_registers.return_value
        result.isError.return_value = False
        result.registers = [250, 600]
        with patch("interop_pymodbus.check"), self.assertRaises(RuntimeError):
            run_pymodbus(client, self.simulator)
        client.write_register.assert_not_called()
        client.write_coil.assert_not_called()
        client.write_registers.assert_not_called()

    @patch("socket.create_connection")
    def test_only_first_response_byte_timeout_counts_as_silence(self, connect):
        stream = connect.return_value.__enter__.return_value
        stream.recv.side_effect = socket.timeout()
        with self.assertRaises(NoReplyTimeout):
            raw_request(self.simulator, b"")
        stream.recv.side_effect = [b""]
        with self.assertRaises(ConnectionError):
            raw_request(self.simulator, b"")
        stream.recv.side_effect = [b"1", socket.timeout()]
        with self.assertRaises(socket.timeout) as partial:
            raw_request(self.simulator, b"")
        self.assertNotIsInstance(partial.exception, NoReplyTimeout)
        connect.side_effect = socket.timeout()
        with self.assertRaises(socket.timeout) as connection:
            raw_request(self.simulator, b"")
        self.assertNotIsInstance(connection.exception, NoReplyTimeout)
