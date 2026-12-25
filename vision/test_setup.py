import os
from pathlib import Path
import subprocess
import tempfile
import unittest


SCRIPT = Path(__file__).with_name("setup.sh")


class SetupTests(unittest.TestCase):
    def setUp(self):
        self.temp = self.enterContext(tempfile.TemporaryDirectory())
        self.directory = Path(self.temp)
        self.calls = self.directory / "calls"
        self.env = {
            **os.environ,
            "PATH": f"{self.directory}:{os.environ['PATH']}",
            "CALLS": str(self.calls),
            "VISION_TOKEN": "a" * 64,
        }
        self.command("docker", """\
printf 'docker %s\\n' "$*" >> "$CALLS"
case "$*" in
  "network ls "*) echo homeapp-network ;;
  "inspect --type container -f {{.State.Running}}"*) echo true ;;
esac
""")
        self.command("curl", 'printf "curl %s\\n" "$*" >> "$CALLS"\n')
        self.command("ip", 'echo "1.1.1.1 via 192.168.1.1 dev eth0 src 192.168.1.42 uid 1000"\n')

    def command(self, name, body):
        path = self.directory / name
        path.write_text("#!/usr/bin/env bash\n" + body)
        path.chmod(0o755)

    def run_setup(self, *args):
        return subprocess.run(
            ["bash", str(SCRIPT), *args],
            env=self.env,
            text=True,
            capture_output=True,
            check=False,
        )

    def recorded_calls(self):
        return self.calls.read_text() if self.calls.exists() else ""

    def test_default_and_exposed_bindings(self):
        for args, address in [((), "127.0.0.1"), (("--expose",), "192.168.1.42")]:
            with self.subTest(args=args):
                self.calls.unlink(missing_ok=True)
                result = self.run_setup(*args)
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertIn(f"--publish {address}:8000:8000", self.recorded_calls())
                self.assertIn(f"http://{address}:8000/health", self.recorded_calls())

    def test_expose_with_custom_network_and_homeapp(self):
        for args in [("--network", "custom", "--expose"), ("--expose", "homeapp")]:
            with self.subTest(args=args):
                self.calls.unlink(missing_ok=True)
                result = self.run_setup(*args)
                self.assertEqual(result.returncode, 0, result.stderr)
                calls = self.recorded_calls()
                self.assertIn("--publish 192.168.1.42:8000:8000", calls)
                if "custom" in args:
                    self.assertIn("--network custom", calls)
                    self.assertNotIn("docker network create", calls)
                else:
                    self.assertIn("docker network connect homeapp-network homeapp", calls)

    def test_explicit_bind_and_conflicting_options(self):
        result = self.run_setup("--network", "custom", "--bind", "10.0.255.8")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("--publish 10.0.255.8:8000:8000", self.recorded_calls())
        self.calls.unlink()
        for args in [("--bind", "192.168.1.10", "--expose"), ("--expose", "--bind", "192.168.1.10")]:
            with self.subTest(args=args):
                result = self.run_setup(*args)
                self.assertNotEqual(result.returncode, 0)
                self.assertEqual(self.recorded_calls(), "")

    def test_invalid_explicit_bind_does_not_touch_docker(self):
        for address in ["256.1.2.3", "192.168.999.10", "192.168.1.256", "192.168.1.010"]:
            with self.subTest(address=address):
                self.calls.unlink(missing_ok=True)
                result = self.run_setup("--bind", address)
                self.assertNotEqual(result.returncode, 0)
                self.assertIn("Expected --bind <host-ipv4>", result.stderr)
                self.assertEqual(self.recorded_calls(), "")

    def test_detection_failure_does_not_touch_docker(self):
        for body in [
            'exit 1\n',
            'echo "local 1.1.1.1 dev lo src 127.0.0.1"\n',
            'echo "1.1.1.1 dev eth0 src 192.168.1.256"\n',
            'echo "no source"\n',
        ]:
            with self.subTest(body=body):
                self.calls.unlink(missing_ok=True)
                self.command("ip", body)
                result = self.run_setup("--expose")
                self.assertNotEqual(result.returncode, 0)
                self.assertIn("Could not detect", result.stderr)
                self.assertEqual(self.recorded_calls(), "")


if __name__ == "__main__":
    unittest.main()
