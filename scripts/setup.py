"""Small Windows setup UI, also packaged as a self-contained executable."""
import argparse
import ctypes
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import tomllib

import install


def resources():
    return Path(sys._MEIPASS) if getattr(sys, "frozen", False) else install.ROOT


class Setup:
    def __init__(self, config_dir, destination, root=None):
        self.root = root or resources()
        self.config_dir, self.destination = Path(config_dir), Path(destination)
        self.version = (self.root / "VERSION").read_text(encoding="utf-8").strip()
        self.runtime = self.root / ("runtime" if (self.root / "runtime").is_dir() else ".build")

    def status(self):
        return install.change("status", self.config_dir, self.destination)

    def apply(self, action, silent=False):
        if action == "enable":
            # Keep license notices accessible after the one-file bundle is closed.
            license_dir = self.destination / "licenses"
            for source in (self.root / "LICENSE", self.root / "NOTICE"):
                install.atomic_write(license_dir / source.name, source.read_bytes())
            extra = self.root / "licenses"
            if extra.is_dir():
                for source in extra.iterdir():
                    if source.is_file():
                        install.atomic_write(license_dir / source.name, source.read_bytes())
        return install.change(action, self.config_dir, self.destination,
                              self.runtime, silent=silent, version=self.version)

    def preview(self, silent=False):
        # A copied runtime survives closing the self-extracting setup window.
        runtime = install.stage_runtime(self.runtime, self.destination)
        argv = [str(runtime / "CoduxDuck.exe"), "--close-after", "20"]
        if silent:
            argv.append("--silent")
        return subprocess.Popen(argv, cwd=runtime, creationflags=subprocess.CREATE_NO_WINDOW)


def check_package(root=None):
    """Exercise the packaged native payload and installer without real user settings."""
    with tempfile.TemporaryDirectory(prefix="codux-duck-package-") as folder:
        base = Path(folder)
        home = base / "test home"
        home.mkdir()
        original = '# preserved\nmodel = "test"\nnotify = ["previous.exe", "space value"]\n'
        (home / "config.toml").write_text(original, encoding="utf-8")
        setup = Setup(home, base / "test install", root)
        setup.apply("enable", silent=True)
        status = setup.status()
        if not status["enabled"] or not status["silent"] or status["version"] != setup.version:
            raise RuntimeError("Packaged setup did not enable correctly")
        settings = json.loads((setup.destination / "settings.json").read_bytes())
        exe = Path(settings["installed_notify"][0])
        subprocess.run([str(exe), "--self-test"], cwd=exe.parent, check=True, timeout=40,
                       creationflags=subprocess.CREATE_NO_WINDOW)
        native = json.loads((exe.parent / "self-test.json").read_bytes())
        if not native["passed"]:
            raise RuntimeError("Packaged native checks failed")
        setup.apply("enable", silent=True)
        if json.loads((setup.destination / "settings.json").read_bytes())["previous_notify"] != ["previous.exe", "space value"]:
            raise RuntimeError("Repeat install created a notification chain")
        setup.apply("disable")
        if tomllib.loads((home / "config.toml").read_text()) != tomllib.loads(original):
            raise RuntimeError("Packaged setup did not restore configuration")
        if setup.status()["enabled"]:
            raise RuntimeError("Packaged setup did not disable")
        # Import and instantiate the bundled UI, but never show it in automation.
        import tkinter as tk
        window = tk.Tk()
        window.withdraw()
        build_ui(window, setup)
        window.update_idletasks()
        window.destroy()
        return {"passed": True, "version": setup.version, "native_checks": native["checks"],
                "install_upgrade_disable": True, "bundled_ui": True}


def build_ui(window, setup):
    import tkinter as tk
    from tkinter import messagebox, ttk

    window.title("codux-duck " + setup.version)
    window.resizable(False, False)
    panel = ttk.Frame(window, padding=24)
    panel.grid(sticky="nsew")
    ttk.Label(panel, text="codux-duck", font=("Segoe UI", 22, "bold")).grid(sticky="w")
    ttk.Label(panel, text="A little duck for finished tasks.", padding=(0, 3, 0, 18)).grid(sticky="w")
    ttk.Label(panel, text="First click shows the session title. Second click dismisses.\n"
                         "Works with the shared Codex / Codux notification setting.").grid(sticky="w")
    status_text = tk.StringVar()
    result_text = tk.StringVar(value="Try a duck first, or enable completion notifications.")
    muted = tk.BooleanVar(value=False)
    ttk.Label(panel, textvariable=status_text, padding=(0, 18, 0, 10),
              font=("Segoe UI", 10, "bold")).grid(sticky="w")
    ttk.Checkbutton(panel, text="Mute quack (applied when enabling)", variable=muted).grid(sticky="w")
    buttons = ttk.Frame(panel, padding=(0, 14, 0, 12))
    buttons.grid(sticky="w")

    def refresh():
        state = setup.status()
        suffix = " - " + state["version"] if state.get("version") else ""
        status_text.set(("Notifications enabled" if state["enabled"] else "Notifications disabled") + suffix)
        muted.set(state["silent"])
        disable.configure(state="normal" if state["enabled"] else "disabled")

    def apply(action):
        try:
            setup.apply(action, muted.get())
            refresh()
            result_text.set("Notifications " + ("enabled." if action == "enable" else "disabled.") +
                            " Restart Codex / Codux to apply.\nYour previous notification handler is preserved.")
        except (OSError, ValueError) as error:
            messagebox.showerror("Could not change notifications", str(error), parent=window)

    def preview():
        try:
            setup.preview(muted.get())
            result_text.set("Test duck shown for 20 seconds. Notification settings were not changed.")
        except (OSError, ValueError) as error:
            messagebox.showerror("Could not start duck", str(error), parent=window)

    ttk.Button(buttons, text="Enable notifications", command=lambda: apply("enable")).grid(row=0, column=0, padx=(0, 8))
    disable = ttk.Button(buttons, text="Disable notifications", command=lambda: apply("disable"))
    disable.grid(row=0, column=1, padx=(0, 8))
    ttk.Button(buttons, text="Test duck", command=preview).grid(row=0, column=2)
    ttk.Label(panel, textvariable=result_text, wraplength=510, width=70).grid(sticky="w")
    ttk.Separator(panel).grid(sticky="ew", pady=(18, 12))
    ttk.Label(panel, text="No background service. No Codux rebuild. Updates are manual.\n"
                         "Keep this setup file to change settings or disable notifications.",
              foreground="#555555").grid(sticky="w")
    try:
        refresh()
    except (OSError, ValueError) as error:
        status_text.set("Could not read notification settings")
        result_text.set(str(error))
        disable.configure(state="disabled")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--action", choices=("enable", "disable", "status"))
    parser.add_argument("--config-directory", type=Path,
                        default=Path(os.environ.get("CODEX_HOME", Path.home() / ".codex")))
    parser.add_argument("--install-directory", type=Path,
                        default=Path(os.environ.get("LOCALAPPDATA", Path.home())) / "Codux/Duck")
    parser.add_argument("--silent", action="store_true")
    parser.add_argument("--check-package", action="store_true")
    parser.add_argument("--report", type=Path)
    args = parser.parse_args(argv)
    try:
        if args.check_package:
            result = check_package()
        elif args.action:
            setup = Setup(args.config_directory, args.install_directory)
            result = setup.status() if args.action == "status" else setup.apply(args.action, args.silent)
        else:
            import tkinter as tk
            try:
                ctypes.windll.shcore.SetProcessDpiAwareness(1)
            except (AttributeError, OSError):
                pass
            window = tk.Tk()
            build_ui(window, Setup(args.config_directory, args.install_directory))
            window.mainloop()
            return 0
        code = 0
    except Exception as error:
        result = {"passed": False, "error": str(error)}
        code = 1
        if not args.report and not args.action and not args.check_package:
            ctypes.windll.user32.MessageBoxW(None, str(error), "codux-duck setup failed", 0x10)
    if args.report:
        install.atomic_write(args.report, (json.dumps(result, indent=2) + "\n").encode())
    if sys.stdout is not None:
        print(json.dumps(result, indent=2))
    return code


if __name__ == "__main__":
    sys.exit(main())
