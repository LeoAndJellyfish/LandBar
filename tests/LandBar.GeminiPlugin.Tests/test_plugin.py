import datetime as dt
import importlib.util
import json
import os
from pathlib import Path
import queue
import subprocess
import sys
import threading
import time
import unittest
from unittest.mock import patch


SOURCE = Path(__file__).resolve().parents[2] / "samples/gemini-balance/plugin.py"
SPEC = importlib.util.spec_from_file_location("gemini_sample", SOURCE)
PLUGIN = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(PLUGIN)


def envelope(name, data, **changes):
    value = {"status": "SUCCESS", "num_turns": 0, "command": {"name": name, "data": data}}
    value.update(changes)
    return json.dumps(value).encode()


USAGE = {"groups": [
    {"name": "Claude and GPT models", "buckets": [{"id": "other-weekly", "window": "weekly", "remaining_fraction": 0}]},
    {"name": "Gemini Models", "buckets": [
        {"id": "gemini-weekly", "window": "weekly", "remaining_fraction": .42, "reset_time": "2030-01-07T00:00:00Z"},
        {"id": "gemini-5h", "window": "5h", "remaining_fraction": .76, "reset_time": "2030-01-01T00:00:00Z"},
        {"id": "gemini-disabled", "window": "monthly", "remaining_fraction": 0, "disabled": True},
    ]},
]}


def texts(node):
    values = [node.get("text", "")]
    for child in node.get("children", []):
        values.extend(texts(child))
    return values


class GeminiPluginChecks(unittest.TestCase):
    def test_gemini_windows_only_with_correct_remaining_fraction_and_reset(self):
        windows = PLUGIN.gemini_windows(USAGE)
        self.assertEqual(["5 小时窗口", "每周窗口"], [window.title for window in windows])
        self.assertEqual([.76, .42], [window.fraction for window in windows])
        self.assertEqual(dt.datetime(2030, 1, 7, tzinfo=dt.timezone.utc), windows[1].resets)

    def test_missing_zero_amount_and_disabled_are_distinct(self):
        rows = [{"id": "gemini-5h", "window": "5h", "remaining_fraction": 0, "reset_time": "1970-01-01T00:00:00Z"},
                {"id": "gemini-daily", "window": "daily", "remaining_amount": "120"},
                {"id": "gemini-weekly", "window": "weekly", "remaining_fraction": True},
                {"id": "gemini-unknown", "window": ["daily"], "remaining_fraction": 1.1}]
        window, amount, unknown, invalid = PLUGIN.gemini_windows({"groups": [{"buckets": rows}]})
        self.assertEqual(0, window.fraction)
        self.assertIsNone(window.resets)
        self.assertIsNone(amount.fraction)
        self.assertEqual("120", amount.amount)
        self.assertIsNone(unknown.fraction)
        self.assertIsNone(invalid.fraction)

    def test_credits_preserve_valid_zero_and_decimal_and_discard_other_fields(self):
        self.assertEqual("0", PLUGIN.credit_balance({"remaining_credits": 0}))
        self.assertEqual("42.125", PLUGIN.credit_balance({"remaining_credits": "42.125", "email": "fixture@example.invalid"}))
        self.assertEqual("不限额", PLUGIN.credit_balance({"unlimited": True}))
        for invalid in (None, False, -1, float("inf"), "https://example.invalid", "no balance"):
            with self.subTest(invalid=invalid):
                self.assertIsNone(PLUGIN.credit_balance({"remaining_credits": invalid}))

    def test_zero_turn_command_envelope_required(self):
        self.assertEqual(USAGE, PLUGIN.command_data(envelope("usage", USAGE), "usage"))
        for wrong in (envelope("usage", USAGE, num_turns=1), envelope("usage", USAGE, num_turns=False),
                      envelope("usage", USAGE, status="ERROR"), envelope("credits", USAGE), b"{}", b"invalid"):
            with self.subTest(wrong=wrong):
                with self.assertRaises(PLUGIN.QueryError):
                    PLUGIN.command_data(wrong, "usage")

    def test_unsupported_or_signed_out_session_clears_old_account_data(self):
        for message in ("You are not signed in: fixture@example.invalid", "Gemini API key mode does not support usage"):
            with self.assertRaises(PLUGIN.QueryError) as raised:
                PLUGIN.command_data(b"", "usage", 2, message.encode())
            self.assertTrue(raised.exception.clear)
            self.assertNotIn("fixture@example.invalid", str(raised.exception))
        with self.assertRaises(PLUGIN.QueryError) as raised:
            PLUGIN.command_data(b"", "usage", 2, b"private transport error")
        self.assertFalse(raised.exception.clear)
        self.assertNotIn("private transport", str(raised.exception))

    def test_verifies_cli_version_before_either_read_only_command(self):
        path = Path(sys.executable)
        calls = []

        def runner(command, stop, timeout):
            calls.append(command[1:])
            if command[1:] == ["--version"]:
                return 0, b"agy version 1.1.10\n", b""
            self.fail("An old CLI must never receive a print invocation.")

        provider = PLUGIN.Antigravity(runner, lambda: path)
        with self.assertRaises(PLUGIN.QueryError):
            provider.fetch(threading.Event())
        self.assertEqual([["--version"]], calls)

    def test_credit_failure_does_not_hide_successful_account_quota(self):
        calls = []

        def runner(command, stop, timeout):
            calls.append(command[1:])
            if command[1:] == ["--version"]:
                return 0, b"agy 1.5.17\n", b""
            self.assertEqual("--print", command[1])
            self.assertIn("--disable-slash-commands=false", command)
            if command[2] == "/usage":
                return 0, envelope("usage", USAGE), b""
            self.assertEqual("/credits", command[2])
            return 2, b"", b"private transient error"

        provider = PLUGIN.Antigravity(runner, lambda: Path(sys.executable))
        snapshot = provider.fetch(threading.Event())
        provider.fetch(threading.Event())
        self.assertTrue(snapshot.credits_failed)
        self.assertIsNone(snapshot.credits)
        self.assertEqual(2, len(snapshot.windows))
        self.assertEqual(1, calls.count(["--version"]))

    def test_views_display_lowest_ratio_staleness_and_separate_credits(self):
        snapshot = PLUGIN.Snapshot(PLUGIN.gemini_windows(USAGE), "0", 1000)
        ring, page = PLUGIN.make_views(snapshot, now=1020)
        self.assertEqual(("42", .42, 28), (ring["root"]["text"], ring["root"]["value"], ring["root"]["width"]))
        self.assertEqual(["left", "right"], ring["placement"]["allowedSides"])
        self.assertTrue(ring["allowStandalone"])
        self.assertEqual("Gemini", page["title"])
        page_text = texts(page["root"])
        self.assertIn("额外 AI 积分  0", page_text)
        self.assertIn("76%", page_text)
        self.assertIn("42%", page_text)
        self.assertNotIn("0%", page_text)
        ring, page = PLUGIN.make_views(snapshot, now=1000 + PLUGIN.STALE_SECONDS + 50)
        self.assertEqual(PLUGIN.MUTED, ring["root"]["color"])
        self.assertIn("额度数据已过期", texts(page["root"]))
        unknown, _ = PLUGIN.make_views(None, "请安装 Antigravity CLI")
        self.assertEqual("—", unknown["root"]["text"])

    def test_only_real_zero_and_full_get_zero_or_hundred_labels(self):
        for fraction, expected in ((None, "—"), (0, "0"), (.001, "<1"), (.58, "58"), (.999, "99"), (1, "100")):
            self.assertEqual(expected, PLUGIN.percent(fraction))

    def test_bounded_cli_timeout_and_output_limit(self):
        stop = threading.Event()
        start = time.monotonic()
        with self.assertRaisesRegex(PLUGIN.QueryError, "超时"):
            PLUGIN.run_cli([sys.executable, "-c", "import time; time.sleep(60)"], stop, .25)
        self.assertLess(time.monotonic() - start, 5)
        with self.assertRaisesRegex(PLUGIN.QueryError, "响应过长"):
            PLUGIN.run_cli([sys.executable, "-c", "print('X' * 200000)"], stop, 3)

    def test_shutdown_reclaims_provider_and_owned_query_promptly(self):
        fixture = """
import importlib.util, sys, time
spec = importlib.util.spec_from_file_location('sample', sys.argv[1])
sample = importlib.util.module_from_spec(spec)
spec.loader.exec_module(sample)
class HaltingCLI:
    def fetch(self, stop):
        sample.run_cli([sys.executable, '-c', 'import time; time.sleep(60)'], stop, 45)
sample.Antigravity = HaltingCLI
sample.main()
"""
        with subprocess.Popen([sys.executable, "-c", fixture, str(SOURCE)], stdin=subprocess.PIPE,
                              stdout=subprocess.PIPE, stderr=subprocess.PIPE) as process:
            lines = queue.Queue()
            reader = threading.Thread(target=lambda: [lines.put(line) for line in process.stdout], daemon=True)
            reader.start()
            try:
                process.stdin.write(b'{"type":"hello","protocolVersion":1}\n')
                process.stdin.flush()
                initial = [json.loads(lines.get(timeout=5)) for _ in range(3)]
                self.assertEqual(["hello", "view", "view"], [message["type"] for message in initial])
                self.assertEqual("—", initial[1]["root"]["text"])
                process.stdin.write(b'{"type":"shutdown"}\n')
                process.stdin.flush()
                self.assertEqual(0, process.wait(timeout=5))
            finally:
                if process.poll() is None:
                    process.kill()
                reader.join(timeout=5)

    def test_auth_failure_pauses_polling_until_refresh(self):
        fixture = """
import importlib.util, sys
spec = importlib.util.spec_from_file_location('sample', sys.argv[1])
sample = importlib.util.module_from_spec(spec)
spec.loader.exec_module(sample)
sample.POLL_SECONDS = .1
sample.MIN_REFRESH_SECONDS = .05
class LoginFixture:
    def __init__(self):
        self.first = True
    def fetch(self, stop):
        if self.first:
            self.first = False
            raise sample.QueryError('需要登录', clear=True)
        return sample.Snapshot((sample.Window('每周窗口', .42, None, None),), '0', sample.time.time())
sample.Antigravity = LoginFixture
sample.main()
"""
        with subprocess.Popen([sys.executable, "-c", fixture, str(SOURCE)], stdin=subprocess.PIPE,
                              stdout=subprocess.PIPE, stderr=subprocess.PIPE) as process:
            lines = queue.Queue()

            def read():
                for line in process.stdout:
                    lines.put(json.loads(line))

            reader = threading.Thread(target=read, daemon=True)
            reader.start()
            try:
                process.stdin.write(b'{"type":"hello","protocolVersion":1}\n')
                process.stdin.flush()
                initial = [lines.get(timeout=5) for _ in range(5)]
                self.assertIn("需要登录", texts(initial[-1]["root"]))
                with self.assertRaises(queue.Empty):
                    lines.get(timeout=.65)
                process.stdin.write(b'{"type":"viewAction","viewId":"quota-page","actionId":"refresh"}\n')
                process.stdin.flush()
                result = [lines.get(timeout=5) for _ in range(2)]
                self.assertEqual("42", result[0]["root"]["text"])
                self.assertIn("额外 AI 积分  0", texts(result[1]["root"]))
                process.stdin.write(b'{"type":"shutdown"}\n')
                process.stdin.flush()
                self.assertEqual(0, process.wait(timeout=5))
            finally:
                if process.poll() is None:
                    process.kill()
                reader.join(timeout=5)

    def test_api_key_and_adc_are_excluded_from_child_environment(self):
        with patch.dict("os.environ", {"GEMINI_API_KEY": "synthetic", "GOOGLE_API_KEY": "synthetic",
                                       "AGY_ADC_AUTH": "true", "GOOGLE_APPLICATION_CREDENTIALS": "synthetic",
                                       "AGY_CLI_INTERACTIVE_HEADLESS": "1"}):
            actual = PLUGIN.cli_environment()
        self.assertTrue({"GEMINI_API_KEY", "GOOGLE_API_KEY", "AGY_ADC_AUTH", "GOOGLE_APPLICATION_CREDENTIALS"}.isdisjoint(actual))
        self.assertEqual("1", actual["AGY_CLI_NONINTERACTIVE_HEADLESS"])
        self.assertNotIn("AGY_CLI_INTERACTIVE_HEADLESS", actual)

    def test_proxy_settings_are_limited_to_the_child_and_respect_explicit_values(self):
        with patch.dict("os.environ", {"HTTPS_PROXY": "http://explicit.invalid:8080"}, clear=True), \
                patch.object(PLUGIN, "getproxies", return_value={"http": "http://system.invalid:8080",
                                                                "https": "http://system.invalid:8080"}):
            actual = PLUGIN.cli_environment()
            self.assertEqual("http://explicit.invalid:8080", actual["HTTPS_PROXY"])
            self.assertEqual("http://system.invalid:8080", actual["HTTP_PROXY"])
        self.assertEqual("1", actual["AGY_CLI_NONINTERACTIVE_HEADLESS"])

    def test_background_cli_disables_self_update_only_in_child(self):
        key = "AGY_CLI_DISABLE_AUTO_UPDATE"
        command = [sys.executable, "-c", f"import os; print(os.environ[{key!r}])"]
        with patch.dict(os.environ, {key: "false"}):
            code, output, errors = PLUGIN.run_cli(command, threading.Event(), 5)
            self.assertEqual("false", os.environ[key])
        self.assertEqual(0, code, errors)
        self.assertEqual(b"true", output.strip())

    def test_offline_probe_failure_skips_cli_and_keeps_error_non_clearing(self):
        calls = []

        def runner(command, stop, timeout):
            calls.append(command[1:])
            if command[1:] == ["--version"]:
                return 0, b"agy 1.5.18\n", b""
            self.fail("CLI quota commands must not run when connectivity probe fails.")

        def failing_probe(stop):
            raise PLUGIN.QueryError("网络暂不可用，等待重连")

        provider = PLUGIN.Antigravity(runner, lambda: Path(sys.executable), probe=failing_probe)
        with self.assertRaises(PLUGIN.QueryError) as raised:
            provider.fetch(threading.Event())
        self.assertFalse(raised.exception.clear)
        self.assertEqual([["--version"]], calls)

    def test_probe_host_uses_http_proxy_tunnel_and_respects_no_proxy(self):
        created = []

        class FakeConnection:
            def __init__(self, host, port, timeout=None, context=None):
                self.host = host
                self.port = port
                self.tunnel = None
                self.connected = False
                self.closed = False
                created.append(self)

            def set_tunnel(self, host, port=None, headers=None):
                self.tunnel = (host, port, headers)

            def connect(self):
                self.connected = True

            def close(self):
                self.closed = True

        sockets = []

        class FakeSocket:
            def __enter__(self):
                return self

            def __exit__(self, exc_type, exc, tb):
                return False

        def fake_create_connection(address, timeout=None):
            sockets.append((address, timeout))
            return FakeSocket()

        with patch.object(PLUGIN.http.client, "HTTPSConnection", FakeConnection), \
                patch.object(PLUGIN.socket, "create_connection", fake_create_connection):
            PLUGIN.probe_host("oauth2.googleapis.com", {})
            self.assertEqual(("oauth2.googleapis.com", 443, None),
                             (created[-1].host, created[-1].port, created[-1].tunnel))
            self.assertTrue(created[-1].connected and created[-1].closed)

            PLUGIN.probe_host("oauth2.googleapis.com", {
                "HTTPS_PROXY": "http://user%40a:p%3Ass@proxy.invalid:8443",
                "NO_PROXY": "localhost,127.0.0.1",
            })
            self.assertEqual(("proxy.invalid", 8443), (created[-1].host, created[-1].port))
            self.assertEqual("oauth2.googleapis.com", created[-1].tunnel[0])
            self.assertEqual(443, created[-1].tunnel[1])
            self.assertIn("Proxy-Authorization", created[-1].tunnel[2])
            self.assertTrue(created[-1].connected and created[-1].closed)

            PLUGIN.probe_host("oauth2.googleapis.com", {
                "HTTPS_PROXY": "http://proxy.invalid:8443",
                "NO_PROXY": ".googleapis.com",
            })
            self.assertEqual(("oauth2.googleapis.com", 443, None),
                             (created[-1].host, created[-1].port, created[-1].tunnel))

            PLUGIN.probe_host("oauth2.googleapis.com", {"HTTPS_PROXY": "socks5h://127.0.0.1:7890"})
            self.assertEqual([(("127.0.0.1", 7890), PLUGIN.PROBE_TIMEOUT_SECONDS)], sockets)

    def test_credits_cached_between_automatic_polls_and_refreshed_when_forced(self):
        calls = []
        credit_value = 10

        def runner(command, stop, timeout):
            calls.append(command[1:])
            if command[1:] == ["--version"]:
                return 0, b"agy 1.5.18\n", b""
            if command[2] == "/usage":
                return 0, envelope("usage", USAGE), b""
            if command[2] == "/credits":
                return 0, envelope("credits", {"remaining_credits": credit_value}), b""
            self.fail(f"Unexpected command: {command}")

        provider = PLUGIN.Antigravity(runner, lambda: Path(sys.executable), probe=lambda stop: None)
        first = provider.fetch(threading.Event())
        self.assertEqual("10", first.credits)
        credit_value = 25
        second = provider.fetch(threading.Event())
        self.assertEqual("10", second.credits)
        self.assertEqual(1, sum(1 for call in calls if "/credits" in call))
        third = provider.fetch(threading.Event(), force=True)
        self.assertEqual("25", third.credits)
        self.assertEqual(2, sum(1 for call in calls if "/credits" in call))

    def test_transient_failure_uses_exponential_backoff_and_manual_refresh_resets(self):
        fixture = """
import importlib.util, json, sys, time
spec = importlib.util.spec_from_file_location('sample', sys.argv[1])
sample = importlib.util.module_from_spec(spec)
spec.loader.exec_module(sample)
sample.POLL_SECONDS = .1
sample.MIN_REFRESH_SECONDS = .05
sample.RETRY_BASE_SECONDS = .35
sample.RETRY_MAX_SECONDS = 1.4
class BackoffFixture:
    def __init__(self):
        self.calls = 0
    def fetch(self, stop, force=False):
        self.calls += 1
        sys.stderr.write(json.dumps({'call': self.calls, 't': time.monotonic(), 'force': force}) + '\\n')
        sys.stderr.flush()
        if self.calls in (1, 2, 3, 5, 6):
            raise sample.QueryError('网络暂不可用，等待重连')
        return sample.Snapshot((sample.Window('每周窗口', .42, None, None),), '0', time.time())
sample.Antigravity = BackoffFixture
sample.main()
"""
        with subprocess.Popen([sys.executable, "-c", fixture, str(SOURCE)], stdin=subprocess.PIPE,
                              stdout=subprocess.PIPE, stderr=subprocess.PIPE) as process:
            lines = queue.Queue()
            events = queue.Queue()
            out_reader = threading.Thread(target=lambda: [lines.put(json.loads(line)) for line in process.stdout], daemon=True)
            err_reader = threading.Thread(target=lambda: [events.put(json.loads(line)) for line in process.stderr], daemon=True)
            out_reader.start()
            err_reader.start()
            try:
                process.stdin.write(b'{"type":"hello","protocolVersion":1}\n')
                process.stdin.flush()
                c1 = events.get(timeout=5)
                c2 = events.get(timeout=5)
                c3 = events.get(timeout=5)
                self.assertGreater(c3["t"] - c2["t"], c2["t"] - c1["t"])
                process.stdin.write(b'{"type":"viewAction","viewId":"quota-page","actionId":"refresh"}\n')
                process.stdin.flush()
                c4 = events.get(timeout=5)
                self.assertTrue(c4["force"])
                c5 = events.get(timeout=5)
                c6 = events.get(timeout=5)
                self.assertLess(c6["t"] - c5["t"], 1.0)
                process.stdin.write(b'{"type":"shutdown"}\n')
                process.stdin.flush()
                self.assertEqual(0, process.wait(timeout=5))
            finally:
                if process.poll() is None:
                    process.kill()
                out_reader.join(timeout=5)
                err_reader.join(timeout=5)

    def test_run_cli_aborts_early_when_interactive_auth_prompt_appears(self):
        script = (
            "import sys, time; "
            "sys.stderr.write('Authentication required. Please visit the URL to log in:\\n"
            "Waiting for authentication (timeout 60s)...\\n'); "
            "sys.stderr.flush(); "
            "time.sleep(30)"
        )
        start = time.monotonic()
        with self.assertRaises(PLUGIN.QueryError) as raised:
            PLUGIN.run_cli([sys.executable, "-c", script], threading.Event(), 20)
        self.assertLess(time.monotonic() - start, 3)
        self.assertTrue(raised.exception.clear)

    def test_cli_1528_plus_checks_login_status_and_uses_usage_subcommand(self):
        calls = []

        def runner(command, stop, timeout):
            args = command[1:]
            calls.append(args)
            if args == ["--version"]:
                return 0, b"1.6.3\n", b""
            if args == ["--log-file", os.devnull, "login", "--status"]:
                return 0, b"Signed in as fixture@example.invalid (Google OAuth).\n", b""
            if args == ["--log-file", os.devnull, "usage", "--output-format", "json"]:
                return 0, envelope("usage", USAGE), b""
            if args[0] == "--print" and args[1] == "/credits":
                return 0, envelope("credits", {"remaining_credits": 15}), b""
            self.fail(f"Unexpected command: {command}")

        provider = PLUGIN.Antigravity(runner, lambda: Path(sys.executable), probe=lambda stop: None)
        snapshot = provider.fetch(threading.Event())
        self.assertEqual("15", snapshot.credits)
        self.assertEqual(2, len(snapshot.windows))
        self.assertEqual([
            ["--version"],
            ["--log-file", os.devnull, "login", "--status"],
            ["--log-file", os.devnull, "usage", "--output-format", "json"],
            ["--print", "/credits", "--output-format", "json", "--print-timeout", "30s",
             "--disable-slash-commands=false", "--log-file", os.devnull],
        ], calls)

    def test_cli_1522_to_1527_skips_login_status_and_uses_usage_subcommand(self):
        calls = []

        def runner(command, stop, timeout):
            args = command[1:]
            calls.append(args)
            if args == ["--version"]:
                return 0, b"1.5.24\n", b""
            if args == ["--log-file", os.devnull, "usage", "--output-format", "json"]:
                return 0, envelope("usage", USAGE), b""
            if args[0] == "--print" and args[1] == "/credits":
                return 0, envelope("credits", {"remaining_credits": 0}), b""
            self.fail(f"Unexpected command: {command}")

        provider = PLUGIN.Antigravity(runner, lambda: Path(sys.executable), probe=lambda stop: None)
        snapshot = provider.fetch(threading.Event())
        self.assertEqual("0", snapshot.credits)
        self.assertFalse(any("login" in call for call in calls))
        self.assertIn(["--log-file", os.devnull, "usage", "--output-format", "json"], calls)

    def test_cli_1528_signed_out_clears_cached_credits_and_skips_quota_commands(self):
        calls = []
        signed_in = True

        def runner(command, stop, timeout):
            args = command[1:]
            calls.append(args)
            if args == ["--version"]:
                return 0, b"1.6.3\n", b""
            if args == ["--log-file", os.devnull, "login", "--status"]:
                return (0, b"Signed in.\n", b"") if signed_in else (1, b"Not signed in.\n", b"")
            if args == ["--log-file", os.devnull, "usage", "--output-format", "json"]:
                return 0, envelope("usage", USAGE), b""
            if args[0] == "--print" and args[1] == "/credits":
                return 0, envelope("credits", {"remaining_credits": 42}), b""
            self.fail(f"Unexpected command: {command}")

        provider = PLUGIN.Antigravity(runner, lambda: Path(sys.executable), probe=lambda stop: None)
        first = provider.fetch(threading.Event())
        self.assertEqual("42", first.credits)
        signed_in = False
        calls.clear()
        with self.assertRaises(PLUGIN.QueryError) as raised:
            provider.fetch(threading.Event())
        self.assertTrue(raised.exception.clear)
        self.assertIsNone(provider.cached_credits)
        self.assertEqual([["--log-file", os.devnull, "login", "--status"]], calls)

    def test_cli_1528_api_key_status_reports_google_login_error_without_quota_commands(self):
        calls = []

        def runner(command, stop, timeout):
            args = command[1:]
            calls.append(args)
            if args == ["--version"]:
                return 0, b"1.6.3\n", b""
            if args == ["--log-file", os.devnull, "login", "--status"]:
                return 1, b"", b"Authenticated with Gemini API key (GEMINI_API_KEY)"
            self.fail(f"Quota commands must not run on unsupported auth: {command}")

        provider = PLUGIN.Antigravity(runner, lambda: Path(sys.executable), probe=lambda stop: None)
        with self.assertRaises(PLUGIN.QueryError) as raised:
            provider.fetch(threading.Event())
        self.assertTrue(raised.exception.clear)
        self.assertEqual("请在 Antigravity CLI 使用 Google 账号登录", str(raised.exception))
        self.assertEqual([
            ["--version"],
            ["--log-file", os.devnull, "login", "--status"],
        ], calls)


if __name__ == "__main__":
    unittest.main()
