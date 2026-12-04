"""Setup UI backend regression tests use temporary configuration only."""
import json
from pathlib import Path
import sys
import tempfile
import tomllib
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
import install
import setup


class SetupTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="codux-duck-setup-")
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.bundle = self.root / "bundle"
        self.runtime = self.bundle / "runtime"
        self.runtime.mkdir(parents=True)
        for name in install.ASSETS:
            (self.runtime / name).write_bytes(name.encode())
        for name, content in (("VERSION", "0.1.0\n"), ("LICENSE", "test license"), ("NOTICE", "test notice")):
            (self.bundle / name).write_text(content)
        (self.bundle / "licenses").mkdir()
        (self.bundle / "licenses/PYTHON-LICENSE.txt").write_text("test Python license")
        self.home = self.root / "home"
        self.home.mkdir()
        self.config = self.home / "config.toml"
        self.config.write_text('model = "before"\n')
        self.app = setup.Setup(self.home, self.root / "installed", self.bundle)

    def test_inspecting_setup_does_not_enable_or_create_runtime(self):
        before = self.config.read_bytes()
        self.assertFalse(self.app.status()["enabled"])
        self.assertEqual(self.config.read_bytes(), before)
        self.assertFalse(self.app.destination.exists())

    def test_packaged_enable_upgrade_disable_and_licenses(self):
        self.app.apply("enable", silent=True)
        self.assertTrue(self.app.status()["enabled"])
        self.assertTrue(self.app.status()["silent"])
        self.assertEqual(self.app.status()["version"], "0.1.0")
        for name in ("LICENSE", "NOTICE", "PYTHON-LICENSE.txt"):
            self.assertTrue((self.app.destination / "licenses" / name).is_file())
        old = json.loads((self.app.destination / "settings.json").read_bytes())["installed_notify"][0]
        (self.runtime / "CoduxDuck.exe").write_bytes(b"updated executable")
        self.app.version = "0.1.1"
        self.app.apply("enable")
        new = json.loads((self.app.destination / "settings.json").read_bytes())["installed_notify"][0]
        self.assertNotEqual(new, old)
        self.assertTrue(Path(old).exists())
        self.assertEqual(self.app.status()["version"], "0.1.1")
        self.config.write_text(self.config.read_text().replace('"before"', '"after"'))
        self.app.apply("disable")
        self.assertEqual(tomllib.loads(self.config.read_text()), {"model": "after"})
        self.assertFalse(self.app.status()["enabled"])

    def test_preview_does_not_change_notify_or_leave_payload_in_bundle(self):
        before = self.config.read_bytes()
        with patch.object(setup.subprocess, "Popen") as process:
            self.app.preview(silent=True)
        argv = process.call_args.args[0]
        self.assertIn("--silent", argv)
        self.assertNotIn("--notify", argv)
        self.assertEqual(argv[1:3], ["--close-after", "20"])
        self.assertTrue(Path(argv[0]).is_relative_to(self.app.destination))
        self.assertEqual(self.config.read_bytes(), before)
        self.assertFalse((self.app.destination / "settings.json").exists())

    def test_foreign_notification_is_not_removed(self):
        self.app.apply("enable")
        self.config.write_text('notify = ["foreign.exe"]\n')
        with self.assertRaisesRegex(ValueError, "Another application"):
            self.app.apply("disable")
        self.assertEqual(tomllib.loads(self.config.read_text())["notify"], ["foreign.exe"])


if __name__ == "__main__":
    unittest.main()
