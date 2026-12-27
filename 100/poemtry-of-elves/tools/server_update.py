# Python 3.10+. The live copy is a source export, not a Git checkout.
# Only a successful check can stage a release. Applying it never needs network access.
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
CACHE = ROOT / "runtime" / "server-update"
MIRROR = CACHE / "mirror.git"
REMOTE = "https://gitlab.com/ilzr1314/poemtry-of-elves.git"
BASE = "1671774245cc4742be06bd1a594e99f648441386"
PENDING = CACHE / "pending.json"
APPLIED = CACHE / "applied.json"
JOURNAL = CACHE / "installing.json"
SERVER, GM = "src/FreshRoot", "GmWeb"
BIN, GBIN = (p + "/bin/Release/net10.0" for p in (SERVER, GM))
TABLES = ("channel_info.etc", "channel_info_s100.etc", "channel_info_s4.etc")
ENV = dict(os.environ, GIT_TERMINAL_PROMPT="0", GCM_INTERACTIVE="Never",
           DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1")


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def source(name):
    p = Path(name)
    if name in TABLES:
        return True
    if p.parent.as_posix() == SERVER:
        return (p.name.lower() not in {"config.json", "blade2021.json", "appsettings.json"}
                and p.suffix in {".cs", ".csproj", ".json", ".etc", ".gz", ".html"})
    if name.startswith(SERVER + "/Pvf/"):
        return p.suffix == ".cs"
    if name.startswith(GM + "/tool-pvflib/"):
        return p.suffix in {".cs", ".csproj"} and not {"bin", "obj"}.intersection(p.parts)
    return name in {GM + "/" + s for s in ("Program.cs", "LocalPvfIndex.cs", "GmWeb.csproj", "index.html")}


def installable(name):
    return (source(name) or name in {BIN + "/FreshRoot.dll", BIN + "/FreshRoot.pdb",
            GBIN + "/GmWeb.dll", GBIN + "/GmWeb.pdb", GBIN + "/PvfLib.dll",
            GBIN + "/PvfLib.pdb", GBIN + "/index.html"})


def safe(root, name):
    parts = name.split("/")
    require(not any(x in ("", ".", "..") or x.endswith((" ", ".")) for x in parts)
            and not set(":\\\0").intersection(name), "invalid update path")
    path = root.joinpath(*parts)
    require(path.resolve() == path and path.is_relative_to(root), "link in update path")
    return path


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest() if path.is_file() else None


def load(path, default=None):
    return json.loads(path.read_bytes()) if path.exists() else default


def save(path, data):
    tmp = path.with_suffix(".tmp")
    with tmp.open("wb") as f:
        f.write(json.dumps(data, sort_keys=True).encode())
        f.flush()
        os.fsync(f.fileno())
    os.replace(tmp, path)


def current():
    rev = load(APPLIED, {"commit": BASE})["commit"]
    require(re.fullmatch("[0-9a-f]{40}", rev), "invalid baseline")
    return rev


def inputs():
    files = [ROOT / t for t in TABLES]
    for folder in (ROOT / SERVER, ROOT / GM):
        files.extend(folder.glob("*"))
    for folder in (ROOT / SERVER / "Pvf", ROOT / GM / "tool-pvflib"):
        files.extend(folder.rglob("*"))
    result = {}
    for path in files:
        name = path.relative_to(ROOT).as_posix()
        if source(name) and path.is_file():
            result[name] = sha(safe(ROOT, name))
    return result


def run(args, cwd=CACHE, timeout=120):
    p = subprocess.run(args, cwd=cwd, env=ENV, stdin=subprocess.DEVNULL,
                       stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=timeout)
    if p.returncode:
        if args[:2] == ["dotnet", "build"]:
            (CACHE / "last-build.log").write_bytes(p.stdout + p.stderr)
        raise RuntimeError("failed: " + " ".join(args[:2]) + " (" + str(p.returncode) + ")")
    return p.stdout


def git(*args):
    return run(["git", *args], MIRROR)


def blob(commit, name):
    entry = git("ls-tree", "-z", commit, "--", name)
    if not entry:
        return None
    require(entry.startswith((b"100644 blob ", b"100755 blob ")), "not a regular file: " + name)
    return git("show", commit + ":" + name)


def text(data):
    if data is None or b"\0" in data:
        return data
    return data.removeprefix(b"\xef\xbb\xbf").replace(b"\r\n", b"\n")


def merge(name, local, old, new):
    if text(local) == text(new) or text(old) == text(new):
        return local
    if text(local) == text(old):
        return new
    require(None not in (local, old, new) and not any(b"\0" in x for x in (local, old, new)),
            "local conflict: " + name)
    with tempfile.TemporaryDirectory(dir=CACHE) as folder:
        for label, data in zip(("local", "base", "remote"), (local, old, new)):
            (Path(folder) / label).write_bytes(text(data))
        try:
            data = run(["git", "merge-file", "-p", "local", "base", "remote"], folder)
        except RuntimeError:
            raise RuntimeError("local conflict: " + name) from None
        if b"\r\n" in local:
            data = data.replace(b"\n", b"\r\n")
        return (b"\xef\xbb\xbf" if local.startswith(b"\xef\xbb\xbf") else b"") + data


def build(stage, project, app, out):
    run(["dotnet", "build", project + "/" + app + ".csproj", "-c", "Release",
         "-p:NuGetAudit=false", "--nologo", "-v:q"], stage, 360)
    require((stage / out / (app + ".dll")).is_file(), "missing build output")
    for ext in (".runtimeconfig.json", ".deps.json"):
        name = out + "/" + app + ext
        require(load(stage / name) == load(ROOT / name), "dependency change requires review: " + name)
    for file in (stage / out).rglob("*"):
        name = file.relative_to(stage).as_posix()
        if file.is_file() and file.suffix == ".dll" and not installable(name):
            require(sha(file) == sha(ROOT / name), "dependency change requires review: " + name)
    return [f.relative_to(stage).as_posix() for f in (stage / out).iterdir()
            if f.is_file() and installable(f.relative_to(stage).as_posix())]


def check():
    require(not JOURNAL.exists(), "pending install recovery on restart")
    base = current()
    tip = run(["git", "ls-remote", "--exit-code", REMOTE, "refs/heads/main"]).split()[0].decode("ascii")
    require(re.fullmatch("[0-9a-f]{40}", tip), "invalid main ref")
    pending = load(PENDING, {})
    if base == tip:
        if pending:
            PENDING.unlink()
        print("CURRENT " + base[:12])
        return
    before = inputs()
    if (pending.get("commit") == tip and pending["inputs"] == before and pending["base"] == base
            and (safe(CACHE, pending["stage"])).is_dir()):
        print("STAGED " + tip[:12])
        return
    if not MIRROR.exists():
        run(["git", "init", "--bare", str(MIRROR)])
    git("config", "remote.origin.url", REMOTE)
    git("config", "remote.origin.promisor", "true")
    git("config", "remote.origin.partialclonefilter", "blob:none")
    git("fetch", "--no-tags", "--filter=blob:none", "--depth=256", "origin",
        "refs/heads/main:refs/remotes/origin/main")
    require(git("rev-parse", "refs/remotes/origin/main").decode().strip() == tip, "main changed during fetch")
    git("merge-base", "--is-ancestor", base, tip)
    paths = git("diff", "--no-renames", "--name-only", "-z", base, tip, "--", SERVER, GM, *TABLES)
    stage = Path(tempfile.mkdtemp(prefix="stage-", dir=CACHE))
    try:
        for name in before:
            dest = safe(stage, name)
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(safe(ROOT, name), dest)
        # A local build input copied by the csproj. Never synchronize activity settings.
        blade = SERVER + "/blade2021.json"
        if safe(ROOT, blade).is_file():
            shutil.copyfile(ROOT / blade, stage / blade)
        changes = []
        for raw in paths.split(b"\0"):
            if not raw:
                continue
            name = raw.decode("utf8")
            if not source(name):
                require(not name.endswith((".cs", ".csproj", ".props", ".targets"))
                        or {"bin", "obj"}.intersection(Path(name).parts), "unsupported source: " + name)
                continue
            dest = safe(stage, name)
            local = dest.read_bytes() if dest.is_file() else None
            data = merge(name, local, blob(base, name), blob(tip, name))
            if data == local:
                continue
            if data is None:
                require(not name.endswith((".etc", ".csproj")), "required file removed: " + name)
                dest.unlink()
            else:
                if name.endswith(".etc"):
                    require(b"[dungeon]" in data and data.count(b"[dungeon]") == data.count(b"[/dungeon]"),
                            "invalid channel table: " + name)
                dest.parent.mkdir(parents=True, exist_ok=True)
                dest.write_bytes(data)
            changes.append(name)
        if any(n.startswith(SERVER + "/") for n in changes):
            changes.extend(build(stage, SERVER, "FreshRoot", BIN))
        if any(n.startswith(GM + "/") for n in changes):
            changes.extend(build(stage, GM, "GmWeb", GBIN))
        files = {}
        for name in changes:
            old, new = sha(safe(ROOT, name)), sha(safe(stage, name))
            if old != new:
                files[name] = [old, new]
        require(inputs() == before, "local sources changed while preparing")
        save(PENDING, dict(base=base, commit=tip, stage=stage.name, inputs=before, files=files))
    except Exception:
        shutil.rmtree(stage, ignore_errors=True)
        raise
    if pending and re.fullmatch("stage-[a-z0-9_]+", pending["stage"]):
        shutil.rmtree(safe(CACHE, pending["stage"]), ignore_errors=True)
    print("STAGED " + tip[:12] + " files=" + str(len(files)))


def replace(src, dest, expected):
    dest.parent.mkdir(parents=True, exist_ok=True)
    if expected is None:
        dest.unlink(missing_ok=True)
        return
    tmp = dest.with_name(dest.name + ".new-" + os.urandom(6).hex())
    try:
        shutil.copyfile(src, tmp)
        require(sha(tmp) == expected, "copy verification failed")
        try:
            os.replace(tmp, dest)
        except PermissionError:
            # Windows can rename a DLL mapped by the current dotnet host.
            moved = tmp.with_suffix(".inuse-" + os.urandom(6).hex())
            os.rename(dest, moved)
            try:
                os.replace(tmp, dest)
            except Exception:
                os.rename(moved, dest)
                raise
            try:
                moved.unlink()
            except PermissionError:
                pass
    finally:
        tmp.unlink(missing_ok=True)


def recover():
    journal = load(JOURNAL)
    backup = safe(CACHE, journal["backup"])
    if current() != journal["commit"]:
        for name, (old, new) in journal["files"].items():
            require(installable(name), "invalid rollback path")
            dest = safe(ROOT, name)
            actual = sha(dest)
            if actual == old:
                continue
            require(actual in (new, None), "local change during rollback: " + name)
            replace(safe(backup, name), dest, old)
        print("ROLLED_BACK " + journal["base"][:12])
    PENDING.unlink(missing_ok=True)
    JOURNAL.unlink()


def apply():
    if JOURNAL.exists():
        recover()
        return
    if not PENDING.exists():
        return
    release = load(PENDING)
    stage = safe(CACHE, release["stage"])
    try:
        require(current() == release["base"] and inputs() == release["inputs"], "local sources changed, will recheck")
        require(re.fullmatch("[0-9a-f]{40}", release["commit"]), "invalid target revision")
        for name, (old, new) in release["files"].items():
            require(installable(name) and sha(safe(ROOT, name)) == old and sha(safe(stage, name)) == new,
                    "file changed since check: " + name)
    except Exception:
        PENDING.unlink()
        raise
    backup = Path(tempfile.mkdtemp(prefix="backup-" + current()[:12] + "-", dir=CACHE))
    for name, (old, new) in release["files"].items():
        if old is not None:
            dest = safe(backup, name)
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(ROOT / name, dest)
            require(sha(dest) == old, "backup verification failed")
    save(backup / "manifest.json", release)
    save(JOURNAL, dict(release, backup=backup.name))
    try:
        for name, (old, new) in release["files"].items():
            dest = safe(ROOT, name)
            require(sha(dest) == old, "concurrent local change: " + name)
            replace(safe(stage, name), dest, new)
            require(sha(dest) == new, "installation verification failed: " + name)
        save(APPLIED, {"commit": release["commit"], "backup": backup.name})
    except Exception:
        recover()
        raise
    PENDING.unlink()
    JOURNAL.unlink()
    shutil.rmtree(stage, ignore_errors=True)
    print("INSTALLED " + release["commit"][:12])


def main(action):
    CACHE.mkdir(exist_ok=True, parents=True)
    with (CACHE / "lock").open("a+b") as lock:
        lock.seek(0)
        if os.name == "nt":
            import msvcrt
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        else:
            import fcntl
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        {"check": check, "apply": apply}[action]()


if __name__ == "__main__":
    try:
        main(sys.argv[1])
    except Exception as exc:
        print("UPDATE_ERROR", str(exc) if isinstance(exc, RuntimeError) else type(exc).__name__)
        sys.exit(1)
