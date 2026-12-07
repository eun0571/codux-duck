"""Isolated configuration preservation and notification forwarding checks."""
import importlib.util
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import time
import tomllib
import unittest

spec = importlib.util.spec_from_file_location("duck_install", Path(__file__).resolve().parents[1] / "scripts/install.py")
install = importlib.util.module_from_spec(spec)
spec.loader.exec_module(install)


class ConfigTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="codux-duck-config-")
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.home, self.destination, self.build = [self.root / x for x in ("home", "installed", "build")]
        self.home.mkdir()
        self.build.mkdir()
        for name in install.ASSETS:
            (self.build / name).write_bytes(name.encode())
        self.path = self.home / "config.toml"

    def change(self, action):
        return install.change(action, self.home, self.destination, self.build)

    def test_enable_preserves_wrapper_and_unrelated_configuration(self):
        raw = b'''# keep this comment\r\nmodel = "test"\r\nnotify = [\r\n  "previous.exe", # wrapper\r\n  "turn-ended", "--previous-notify", '["old alarm.exe"]',\r\n]\r\n[tui]\r\nstatus_line = ["weekly-limit"]\r\n'''
        self.path.write_bytes(raw)
        result = self.change("enable")
        new = tomllib.loads(self.path.read_text())
        old = tomllib.loads(raw.decode())
        hook = new.pop("notify")
        prior = old.pop("notify")
        self.assertEqual(new, old)
        self.assertEqual(Path(result["backup"]).read_bytes(), raw)
        self.assertIn("# keep this comment", self.path.read_text())
        self.assertEqual(json.loads((self.destination / "settings.json").read_bytes())["previous_notify"], prior)
        self.assertEqual(json.loads((self.destination / "settings.json").read_bytes())["codex_home"], str(self.home.resolve()))
        self.assertEqual(hook[1], "--notify")
        self.assertTrue(self.change("status")["enabled"])
        self.change("enable")
        self.assertEqual(json.loads((self.destination / "settings.json").read_bytes())["previous_notify"], prior)

    def test_disable_preserves_edits_made_since_install(self):
        self.path.write_text('notify = ["existing.exe"]\nmodel = "before"\n')
        self.change("enable")
        self.path.write_text(self.path.read_text().replace('"before"', '"after"'))
        self.change("disable")
        self.assertEqual(tomllib.loads(self.path.read_text()), {"notify": ["existing.exe"], "model": "after"})

    def test_absent_notify_and_empty_notify_restore_distinctly(self):
        for text in ('model = "test"\n', 'notify = []\nmodel = "test"\n'):
            self.path.write_text(text)
            self.change("enable")
            self.change("disable")
            self.assertEqual(tomllib.loads(self.path.read_text()), tomllib.loads(text))

    def test_quotes_comments_and_nested_notify_do_not_confuse_root_edit(self):
        text = '''description = """\nnotify = ["inside a string"]\n"""\n"notify" = ["exe", '#[]', "escaped \\\" quote", "tail\\\\"] # keep\n[profiles.test]\nnotify = ["nested.exe"]\n'''
        old = tomllib.loads(text)
        result = install.replace_notify(text.encode(), ["new.exe"])
        self.assertEqual(tomllib.loads(result.decode()), {**old, "notify": ["new.exe"]})
        self.assertIn('# keep', result.decode())

    def test_conflicting_new_notifier_is_not_overwritten_on_disable(self):
        self.path.write_text('model = "test"\n')
        self.change("enable")
        self.path.write_text('notify = ["someone-else.exe"]\n')
        before = self.path.read_bytes()
        with self.assertRaisesRegex(ValueError, "Another application"):
            self.change("disable")
        self.assertEqual(self.path.read_bytes(), before)

    def test_invalid_configuration_never_changes(self):
        for text in ('notify = 3\n', 'notify = [oops\n'):
            self.path.write_text(text)
            with self.assertRaises(ValueError):
                self.change("enable")
            self.assertEqual(self.path.read_text(), text)

    def write_notify(self, argv):
        self.path.write_text('notify = ' + json.dumps(argv) + '\nmodel = "test"\n')

    @staticmethod
    def wrapper(child, executable="C:/Program Files/Codex/codex-computer-use.exe"):
        return [executable, "turn-ended", "--previous-notify", json.dumps(child)]

    def test_update_and_disable_after_computer_use_wraps_our_hook(self):
        original = ["C:/Program Files/Codex/codex-computer-use.exe", "turn-ended"]
        self.write_notify(original)
        self.change("enable")
        old_hook = tomllib.loads(self.path.read_text())["notify"]
        self.write_notify(self.wrapper(old_hook))  # The app rewrites notify on startup.
        self.assertTrue(self.change("status")["enabled"])
        (self.build / "CoduxDuck.exe").write_bytes(b"new companion build")
        self.change("enable")
        current = tomllib.loads(self.path.read_text())["notify"]
        stored = json.loads((self.destination / "settings.json").read_bytes())
        self.assertEqual(current[:3], [*original, "--previous-notify"])
        self.assertEqual(json.loads(current[3]), stored["installed_notify"])
        self.assertNotEqual(old_hook[0], stored["installed_notify"][0])
        self.assertEqual(stored["previous_notify"], [], "the outer computer-use wrapper already handles its notification")
        self.assertTrue(self.change("status")["enabled"])
        self.change("enable")
        self.assertEqual(tomllib.loads(self.path.read_text())["notify"], current)
        self.change("disable")
        self.assertEqual(tomllib.loads(self.path.read_text())["notify"], original)

    def test_wrapped_disable_keeps_original_downstream_alarm(self):
        alarm = ["sound-player.exe", "space value"]
        original = self.wrapper(alarm)
        self.write_notify(original)
        self.change("enable")
        hook = tomllib.loads(self.path.read_text())["notify"]
        self.write_notify(self.wrapper(hook))
        self.change("disable")
        restored = tomllib.loads(self.path.read_text())["notify"]
        self.assertEqual(restored[:3], original[:3])
        self.assertEqual(json.loads(restored[3]), alarm)

    def test_distinct_wrappers_are_preserved(self):
        first = "C:/Version1/codex-computer-use.exe"
        second = "C:/Version2/codex-computer-use.exe"
        self.write_notify(["original.exe"])
        self.change("enable")
        hook = tomllib.loads(self.path.read_text())["notify"]
        self.write_notify(self.wrapper(self.wrapper(hook, first), second))
        self.change("enable")
        current = tomllib.loads(self.path.read_text())["notify"]
        self.assertEqual(current[0], second)
        self.assertEqual(json.loads(current[3])[0], first)
        self.change("disable")
        restored = tomllib.loads(self.path.read_text())["notify"]
        self.assertEqual(json.loads(json.loads(restored[3])[3]), ["original.exe"])

    def test_foreign_duck_inside_wrapper_still_refuses_upgrade(self):
        self.write_notify(["original.exe"])
        self.change("enable")
        foreign = ["C:/another/CoduxDuck.exe", "--notify", "--settings", "C:/another/settings.json"]
        self.write_notify(self.wrapper(foreign))
        before = self.path.read_bytes()
        self.assertFalse(self.change("status")["enabled"])
        with self.assertRaisesRegex(ValueError, "different owner"):
            self.change("enable")
        self.assertEqual(self.path.read_bytes(), before)


@unittest.skipUnless(os.name == "nt", "Windows native argv forwarding")
class ForwardTests(unittest.TestCase):
    def test_real_proxy_forwards_disabled_and_unsupported_events_without_a_window(self):
        executable = install.ROOT / ".build/CoduxDuck.exe"
        self.assertTrue(executable.is_file(), "Run scripts/build.ps1 -Check first")
        with tempfile.TemporaryDirectory(prefix="codux-duck-forward-") as directory:
            root = Path(directory)
            cases = ((False, "agent-turn-complete", False, "disabled"),
                     (True, "unrelated-event", False, "unsupported-or-invalid-event"),
                     (True, "agent-turn-complete", True, "already-shown"))
            for index, (enabled, event_type, replay, reason) in enumerate(cases):
                output = root / f"{index}.json"
                settings = root / "settings.json"
                settings.write_text(json.dumps({"schema": 1, "state_directory": directory,
                    "previous_notify": [str(executable), "--self-test-argv", str(output), "space ' & value"],
                    "enabled": enabled, "silent": True}))
                payload = json.dumps({"type": event_type, "thread-id": "one", "turn-id": "two",
                                      "client": "codex-tui", "cwd": "C:/private-project-name",
                                      "input-messages": ["PRIVATE_PROMPT_SENTINEL"],
                                      "last-assistant-message": "PRIVATE_ANSWER_SENTINEL quotes \" ; & | \uD55C\uAE00"})
                event_key = hashlib.sha256(b'["one","two"]').hexdigest()
                if replay:
                    (root / "events").mkdir(exist_ok=True)
                    (root / "events" / f"{event_key}.done").write_text("already seen")
                result = subprocess.run([str(executable), "--notify", "--settings", str(settings), payload], timeout=10)
                self.assertEqual(result.returncode, 0)
                deadline = time.monotonic() + 5
                while not output.exists() and time.monotonic() < deadline:
                    time.sleep(.01)
                self.assertTrue(output.exists())
                for attempt in range(50):
                    try:
                        received = json.loads(output.read_bytes())
                        break
                    except (OSError, ValueError):
                        time.sleep(.01)
                else:
                    self.fail("Previous notifier output was not readable")
                self.assertEqual(received, ["space ' & value", payload])
                records = sorted((root / "diagnostics").glob("*.json"))
                self.assertEqual(len(records), index + 1)
                raw = records[-1].read_text()
                record = json.loads(raw)
                self.assertEqual((record["phase"], record["reason"]), ("suppressed", reason))
                self.assertEqual(record["source"], "notify")
                self.assertEqual(record["client"], "codex-tui")
                self.assertEqual(record["input_message_count"], 1)
                self.assertTrue(record["has_assistant_message"])
                self.assertEqual(record["schema"], 2)
                self.assertEqual(record["notification_evidence"]["message_sha256"],
                                 hashlib.sha256(json.loads(payload)["last-assistant-message"].encode()).hexdigest())
                self.assertNotIn("turn_evidence", record, "Suppressed notifications must not scan sessions")
                self.assertEqual(record["thread-id_hash"], hashlib.sha256(b"one").hexdigest())
                self.assertEqual(record["process_origin"]["status"], "captured")
                self.assertTrue(record["process_origin"]["ancestors"])
                for private in ("PRIVATE_PROMPT_SENTINEL", "PRIVATE_ANSWER_SENTINEL", "private-project-name"):
                    self.assertNotIn(private, raw)
                self.assertNotIn("command_line", raw)
                self.assertFalse(list((root / "diagnostics").glob("*.tmp")))
            self.assertFalse((root / "traces").exists(), "Ignored events must not show a window")


if __name__ == "__main__":
    unittest.main()
