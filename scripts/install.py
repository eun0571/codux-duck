"""Connect the optional duck to the shared Codex/Codux completion notification."""
import argparse
import hashlib
import json
import ntpath
import os
from pathlib import Path
import re
import shutil
import tempfile
import tomllib
import uuid

ROOT = Path(__file__).resolve().parents[1]
ASSETS = ("CoduxDuck.exe", "animation.json", "spritesheet.png", "quack.wav")


def atomic_write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as stream:
        temporary = Path(stream.name)
        stream.write(data)
    try:
        os.replace(temporary, path)
    finally:
        temporary.unlink(missing_ok=True)


def array_end(text, start):
    """Locate one TOML array, respecting quoted strings and comments."""
    position = start
    while position < len(text) and text[position].isspace():
        position += 1
    if text[position:position + 1] != "[":
        raise ValueError("Expected a notify array")
    depth, quote, comment = 0, None, False
    while position < len(text):
        char = text[position]
        if comment:
            if char == "\n":
                comment = False
            position += 1
            continue
        if quote:
            if quote.startswith('"') and char == "\\":
                position += 2
                continue
            if text.startswith(quote, position):
                position += len(quote)
                quote = None
            else:
                position += 1
            continue
        if char in "\"'":
            quote = char * 3 if text.startswith(char * 3, position) else char
            position += len(quote)
            continue
        if char == "#":
            comment = True
        elif char == "[":
            depth += 1
        elif char == "]":
            depth -= 1
            if depth == 0:
                return position + 1
        position += 1
    raise ValueError("Unterminated notify array")


def replace_notify(raw, replacement):
    """Change only the top-level notify value; verify the complete TOML before saving."""
    text = raw.decode("utf-8-sig")
    original = tomllib.loads(text)
    expected = dict(original)
    if replacement is None:
        expected.pop("notify", None)
    else:
        expected["notify"] = replacement
    literal = json.dumps(replacement, ensure_ascii=False)
    if "notify" not in original:
        newline = "\r\n" if "\r\n" in text else "\n"
        candidate = text if replacement is None else f"notify = {literal}{newline}" + text
        if tomllib.loads(candidate) != expected:
            raise ValueError("Cannot add a root notify setting safely")
        return candidate.encode("utf-8")
    candidates = []
    for match in re.finditer(r'''(?m)^[ \t]*(?:notify|"notify"|'notify')[ \t]*=''', text):
        try:
            end = array_end(text, match.end())
            candidate = (text[:match.start()] + text[end:] if replacement is None else
                         text[:match.end()] + " " + literal + text[end:])
            # This also rejects matches inside comments, strings, or nested tables.
            if tomllib.loads(candidate) == expected:
                candidates.append(candidate)
        except (ValueError, tomllib.TOMLDecodeError):
            continue
    if len(candidates) != 1:
        raise ValueError("Cannot locate the root notify setting safely; no configuration was changed")
    return candidates[0].encode("utf-8")


def read_settings(path):
    if not path.exists():
        return None
    data = json.loads(path.read_bytes())
    if data.get("schema") != 1:
        raise ValueError("Unknown duck settings schema")
    return data


def wrapper_parts(argv):
    """Recognize only the computer-use wrapper's documented previous-notify argv."""
    if (len(argv) < 2 or ntpath.basename(argv[0]).lower() != "codex-computer-use.exe"
            or argv[1] != "turn-ended"):
        return None
    indices = [i for i, arg in enumerate(argv) if arg == "--previous-notify"]
    if not indices:
        return list(argv), None, None
    if len(indices) != 1 or indices[0] + 1 >= len(argv):
        raise ValueError("Ambiguous computer-use notification wrapper; no settings were changed")
    index = indices[0]
    child = json.loads(argv[index + 1])
    if not isinstance(child, list) or any(not isinstance(arg, str) for arg in child):
        raise ValueError("The previous-notify value must be an array of strings")
    return argv[:index] + argv[index + 2:], index, child


def find_owned_hook(argv, installed):
    """Return outer wrappers only when the exact registered hook is reachable."""
    if not installed:
        return None
    wrappers = []
    for _ in range(16):
        if argv == installed:
            return wrappers
        parts = wrapper_parts(argv)
        if parts is None or parts[2] is None:
            return None
        wrappers.append(list(argv))
        argv = parts[2]
    raise ValueError("Notification wrapper nesting is too deep; no settings were changed")


def rebuild_wrappers(wrappers, child):
    for wrapper in reversed(wrappers):
        base, index, _ = wrapper_parts(wrapper)
        if not child:
            child = base  # A terminal wrapper needs no empty --previous-notify argument.
        else:
            child = wrapper[:index + 1] + [json.dumps(child, ensure_ascii=False)] + wrapper[index + 2:]
    return child


def forwarded_notifier(previous, wrappers):
    """An identical outer computer-use handler must not be called again by the duck."""
    def signature(base):
        return (ntpath.normcase(ntpath.normpath(base[0])), *base[1:])
    outer = {signature(wrapper_parts(argv)[0]) for argv in wrappers}
    for _ in range(16):
        parts = wrapper_parts(previous)
        if parts is None or signature(parts[0]) not in outer:
            return previous
        previous = parts[2] or []
    raise ValueError("Previous notification nesting is too deep; no settings were changed")


def stage_runtime(build, destination):
    digest = hashlib.sha256()
    for name in ASSETS:
        source = build / name
        if not source.is_file() or source.is_symlink():
            raise ValueError(f"Build the duck first; missing or unsafe file: {name}")
        digest.update(name.encode())
        digest.update(hashlib.sha256(source.read_bytes()).digest())
    runtime = destination / "runtimes" / digest.hexdigest()[:24]
    runtime.mkdir(parents=True, exist_ok=True)
    for name in ASSETS:
        target = runtime / name
        if target.exists():
            if target.is_symlink() or target.read_bytes() != (build / name).read_bytes():
                raise ValueError(f"Installed runtime differs: {target}")
        else:
            shutil.copyfile(build / name, target)
    return runtime


def change(action, config_dir, destination, build=ROOT / ".build", silent=False, version=None):
    if action not in ("enable", "disable", "status"):
        raise ValueError("Unknown installation action")
    config_dir, destination, build = config_dir.resolve(), destination.resolve(), build.resolve()
    config = config_dir / "config.toml"
    raw = config.read_bytes() if config.exists() else b""
    parsed = tomllib.loads(raw.decode("utf-8-sig"))
    previous = parsed.get("notify", [])
    if not isinstance(previous, list) or any(not isinstance(arg, str) for arg in previous):
        raise ValueError("Existing notify must be an array of strings")
    settings_path = destination / "settings.json"
    stored = read_settings(settings_path)
    wrappers = find_owned_hook(previous, stored.get("installed_notify")) if stored else None
    active = bool(stored and stored.get("enabled") and wrappers is not None)
    if action == "status":
        return {"enabled": active, "scope": "shared Codex/Codux user config", "config": str(config),
                "runtime": str(destination), "wrapper_depth": len(wrappers) if wrappers is not None else None,
                "version": stored.get("version") if stored else None,
                "silent": bool(stored and stored.get("silent")),
                "restart_required_after_changes": True}
    if action == "disable":
        if not stored or not stored.get("enabled"):
            return {"enabled": False, "changed": False}
        if not active:
            raise ValueError("Another application changed notify; refusing to replace its settings")
        prior = forwarded_notifier(stored["previous_notify"], wrappers)
        replacement = rebuild_wrappers(wrappers, prior) if wrappers else (
            prior if stored["previous_notify_present"] else None)
        updated = replace_notify(raw, replacement)
        data = {**stored, "enabled": False, "previous_notify": prior}
    else:
        if stored and wrappers is not None:
            prior = forwarded_notifier(stored["previous_notify"], wrappers)
            present = stored["previous_notify_present"]
        else:
            if any("coduxduck.exe" in arg.lower() for arg in previous):
                raise ValueError("An existing duck hook has a different owner; refusing to create a notification loop")
            prior, present = previous, "notify" in parsed
        runtime = stage_runtime(build, destination)
        installed = [str(runtime / "CoduxDuck.exe"), "--notify", "--settings", str(settings_path)]
        replacement = rebuild_wrappers(wrappers or [], installed)
        updated = replace_notify(raw, replacement)
        data = {"schema": 1, "enabled": True, "silent": silent,
                "codex_home": str(config_dir),
                "state_directory": str(destination), "previous_notify": prior,
                "previous_notify_present": present, "installed_notify": installed}
        if version is not None:
            data["version"] = version
    # Back up the original bytes; never restore the whole backup over later user edits.
    config_dir.mkdir(parents=True, exist_ok=True)
    backup = config_dir / ("config.toml.before-duck-" + uuid.uuid4().hex + ".bak")
    atomic_write(backup, raw)
    settings_before = settings_path.read_bytes() if settings_path.exists() else None
    if (config.read_bytes() if config.exists() else b"") != raw:
        raise ValueError("Configuration changed during installation; retry")
    atomic_write(settings_path, (json.dumps(data, indent=2) + "\n").encode())
    try:
        atomic_write(config, updated)
    except OSError:
        if settings_before is not None:
            atomic_write(settings_path, settings_before)
        else:
            settings_path.unlink(missing_ok=True)
        raise
    return {"enabled": data["enabled"], "changed": True, "backup": str(backup),
            "scope": "shared Codex/Codux user config", "restart_required": True,
            "previous_notification_preserved": True}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--action", choices=["enable", "disable", "status"], default="status")
    parser.add_argument("--config-directory", type=Path,
                        default=Path(os.environ.get("CODEX_HOME", Path.home() / ".codex")))
    parser.add_argument("--install-directory", type=Path,
                        default=Path(os.environ.get("LOCALAPPDATA", Path.home())) / "Codux/Duck")
    parser.add_argument("--silent", action="store_true")
    args = parser.parse_args()
    try:
        print(json.dumps(change(args.action, args.config_directory, args.install_directory,
                                silent=args.silent), indent=2))
    except (OSError, ValueError) as error:
        parser.exit(1, f"ERROR: {error}\n")
