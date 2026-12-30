"""Read-only, single-package loader for the 115CN offline compatibility checks."""
from contextlib import contextmanager, nullcontext
from dataclasses import dataclass
import json
from pathlib import Path, PureWindowsPath
import re
import stat
from zipfile import BadZipFile, ZipFile


@dataclass
class Robot:
    package_id: str
    robot_id: str
    profile: dict
    source: str
    spawn: dict
    config: dict
    events: list
    combat: dict
    tactics: str | None


def _check(ok, message):
    if not ok:
        raise ValueError(message)


def _relative(name):
    _check(isinstance(name, str) and 0 < len(name) <= 240 and
           not re.search(r'[\\:<>"|?*\x00-\x1f]', name) and
           all(p and not p.endswith((" ", ".")) and not PureWindowsPath(p).is_reserved()
               for p in name.split("/")), "unsafe MOD path")
    return name


def _stat(path):
    info = path.lstat()
    _check(not stat.S_ISLNK(info.st_mode) and
           not getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT,
           "links are not supported in MOD packages")
    _check(stat.S_ISREG(info.st_mode) or stat.S_ISDIR(info.st_mode), "not a regular file or folder")
    return info


def _entries(path, archive):
    if archive:
        for entry in archive.infolist():
            kind = stat.S_IFMT(entry.external_attr >> 16)
            _check(kind in (0, stat.S_IFREG, stat.S_IFDIR) and not entry.external_attr & 0x400,
                   "archive links are not supported")
            _check(not entry.flag_bits & 1, "encrypted MOD archives are not supported")
            yield entry.orig_filename.removesuffix("/"), entry.is_dir(), entry.file_size, entry
    else:
        pending = [path]
        while pending:
            for child in pending.pop().iterdir():
                info = _stat(child)
                folder = stat.S_ISDIR(info.st_mode)
                yield child.relative_to(path).as_posix(), folder, info.st_size, child
                if folder:
                    pending.append(child)


@contextmanager
def _reader(path):
    path = Path(path)
    info = _stat(path)
    folder = stat.S_ISDIR(info.st_mode)
    if not folder:
        _check(path.suffix.lower() in (".zip", ".dnfmod") and info.st_size <= 64 << 20,
               "expected a directory or .zip/.dnfmod up to 64 MiB")
    try:
        with nullcontext() if folder else ZipFile(path) as archive:
            files, seen, total = {}, set(), 0
            for name, is_dir, size, item in _entries(path, archive):
                key = _relative(name).casefold()
                _check(key not in seen and len(seen) < 4096, "duplicate entry or too many entries")
                seen.add(key)
                if not is_dir:
                    total += size
                    _check(total <= 64 << 20, "MOD exceeds 64 MiB uncompressed")
                    files[name] = (item, size)
            manifests = [k for k in files if k.split("/")[-1] == "mod.json" and k.count("/") <= 1]
            _check(len(manifests) == 1, "expected one mod.json at root or one level below")
            prefix = manifests[0].removesuffix("mod.json")
            _check(all(k.startswith(prefix) for k in files), "multiple package roots")

            def read(name, limit=16 << 20):
                key = prefix + _relative(name)
                _check(key in files, f"missing MOD entry: {name}")
                item, size = files[key]
                _check(size <= limit, f"MOD entry too large: {name}")
                with archive.open(item) if archive else item.open("rb") as stream:
                    data = stream.read(size + 1)
                _check(len(data) == size, f"MOD entry changed: {name}")
                return data

            yield read
    except (BadZipFile, NotImplementedError) as exc:
        raise ValueError("invalid or unsupported MOD archive") from exc


def read_entry(path, name: str) -> bytes:
    """Read an exact package-relative path without writing or extracting any files."""
    with _reader(path) as read:
        return read(name)


def _object(value):
    _check(isinstance(value, dict), "expected JSON object")
    return value


def _id(value):
    _check(isinstance(value, str) and re.fullmatch("[a-z0-9_-]{1,64}", value), "invalid MOD identifier")
    return value


def select_components(components, selected=None):
    """Return component definitions and the closure of enabled component IDs."""
    _check(isinstance(components, list) and components, "missing components")
    by_id = {_id(_object(c).get("id")): c for c in components}
    _check(len(by_id) == len(components), "duplicate component")
    if selected is None:
        selected = [k for k, c in by_id.items() if c.get("defaultSelected") is True]
    pending = [selected] if isinstance(selected, str) else list(selected)
    enabled, groups = set(), set()
    while pending:
        key = _id(pending.pop())
        _check(key in by_id, f"unknown component: {key}")
        if key in enabled:
            continue
        enabled.add(key)
        component = by_id[key]
        group = component.get("exclusiveGroup", "")
        _check(isinstance(group, str) and group not in groups, "conflicting exclusiveGroup")
        if group:
            groups.add(group)
        requires = component.get("requires", [])
        _check(isinstance(requires, list), "invalid component requires")
        pending.extend(requires)
    return by_id, enabled


def load_package(path, selected=None) -> list[Robot]:
    """Resolve component defaults and prerequisites, never run any Lua code."""
    with _reader(path) as read:
        mod = _object(json.loads(read("mod.json", 2 << 20).decode("utf-8-sig")))
        _check(type(mod.get("schema")) is int and mod["schema"] == 1 and
               mod.get("client") == "115CN" and mod.get("kind") == "script",
               "expected 115CN schema 1 script MOD")
        package_id = _id(mod.get("id"))
        for key in ("requires", "conflicts", "dependencies", "permissions"):
            _check(not mod.get(key), f"{key} not supported by single-package checks")
        server = _object(mod.get("server"))
        _check(server.get("apiVersion") == 5 and not server.get("ai"), "only apiVersion 5 supported")
        components, enabled = select_components(mod.get("components"), selected)
        robots = server.get("robots")
        _check(isinstance(robots, list) and 0 < len(robots) <= 500, "expected 1..500 robots")
        result, ids, script_bytes = [], set(), 0

        def script(name):
            nonlocal script_bytes
            _check(_relative(name).endswith(".lua"), "expected .lua script")
            data = read(name, 64 << 10)
            script_bytes += len(data)
            _check(script_bytes <= 16 << 20, "total scripts exceed 16 MiB")
            return data.decode("utf-8-sig")

        for robot in robots:
            rid = _id(_object(robot).get("id"))
            _check(rid not in ids, "duplicate robot")
            ids.add(rid)
            component = _id(robot.get("component"))
            _check(component in components, "unknown robot component")
            if component not in enabled:
                continue
            for key in ("targets", "stall", "shop"):
                _check(not robot.get(key), f"unsupported robot feature: {key}")
            profile_path = _relative(robot.get("profile"))
            _check(profile_path.endswith(".json"), "expected .json profile")
            profile = _object(json.loads(read(profile_path, 16 << 10).decode("utf-8-sig")))
            config = _object(robot.get("config", {}))
            _check(len(json.dumps(config, ensure_ascii=False, separators=(",", ":")).encode()) <= 16 << 10,
                   "config exceeds 16 KiB")
            events = robot.get("events", [])
            _check(isinstance(events, list) and all(isinstance(e, str) or
                   isinstance(e, dict) and isinstance(e.get("type"), str) for e in events),
                   "invalid event subscription")
            combat = _object(robot.get("combat", {}))
            _check(combat.get("defaultMode", "stay") in ("stay", "native", "scripted"), "invalid combat mode")
            tactics = script(combat["source"]) if "source" in combat else None
            result.append(Robot(package_id, rid, profile, script(robot.get("source")),
                                _object(robot.get("spawn", {})), config, events, combat, tactics))
        return result
