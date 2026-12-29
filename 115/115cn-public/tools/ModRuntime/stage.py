"""Stage a private Windows Python 3.12/Lua 5.4 runtime next to the built server."""
from pathlib import Path
import shutil
import sys
import zipfile
import importlib.metadata
import lupa.lua54


def stage(server):
    source = Path(__file__).resolve().parent
    out = server / "ModRuntime"
    if not (server / "DNF115CN.Server.dll").is_file() or source == out.resolve():
        raise ValueError("expected a built Server directory")
    if sys.version_info[:2] != (3, 12) or sys.platform != "win32":
        raise ValueError("Windows Python 3.12 is required")
    home = Path(sys.base_prefix)
    py = out / "python"
    py.mkdir(exist_ok=True, parents=True)
    for name in ["python.exe", "python312.dll", "python3.dll", "LICENSE.txt"]:
        shutil.copy2(home / name, py)
    for dll in home.glob("vcruntime*.dll"):
        shutil.copy2(dll, py)
    for name in ["_bz2.pyd", "_lzma.pyd", "_hashlib.pyd", "_sha2.pyd", "libcrypto-3.dll", "_decimal.pyd"]:
        if (home / "DLLs" / name).is_file():
            shutil.copy2(home / "DLLs" / name, py)
    with zipfile.ZipFile(py / "python312.zip", "w", zipfile.ZIP_DEFLATED) as z:
        for path in (home / "Lib").rglob("*.py"):
            rel = path.relative_to(home / "Lib")
            if rel.parts[0] not in {"site-packages", "test", "idlelib", "tkinter", "turtledemo", "ensurepip"}:
                z.write(path, rel.as_posix())
    (py / "python312._pth").write_text("python312.zip\n.\n", encoding="ascii")
    (out / "lupa").mkdir(exist_ok=True)
    (out / "lupa" / "__init__.py").write_text("", encoding="ascii")
    shutil.copy2(lupa.lua54.__file__, out / "lupa")
    for item in importlib.metadata.files("lupa"):
        if "license" in item.name.lower():
            shutil.copy2(item.locate(), out / "lupa" / item.name)
    for name in ["packages.py", "worker.py", "host.py", "behavior.lua"]:
        shutil.copy2(source / name, out)
    (out / "runtime.json").write_text('{"apiVersion":5,"python":"3.12","lua":"5.4"}\n', encoding="ascii")


if __name__ == "__main__":
    stage(Path(sys.argv[1]).resolve())
