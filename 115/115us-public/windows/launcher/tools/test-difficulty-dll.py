"""Run the DLL in a synthetic DFO.exe; never opens the real game process."""
import ctypes
import json
import os
import pathlib
import shutil
import struct
import subprocess
import time
import re
import socket
import urllib.request

ROOT = pathlib.Path(__file__).resolve().parents[1]
CASE = ROOT / "build" / "dll-fixture"
DIR = CASE / ".115us-gmtool"
XOR = 0x1F2A015C4BFA2B1C
kernel = ctypes.WinDLL("kernel32", use_last_error=True)
kernel.OpenProcess.argtypes = [ctypes.c_uint32, ctypes.c_int, ctypes.c_uint32]
kernel.OpenProcess.restype = ctypes.c_void_p
kernel.ReadProcessMemory.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
kernel.WriteProcessMemory.argtypes = kernel.ReadProcessMemory.argtypes
kernel.CloseHandle.argtypes = [ctypes.c_void_p]

# Generate only the synthetic host's fingerprint bytes from the current executor.
CASE.mkdir(parents=True,exist_ok=True)
source = (ROOT / "gm" / "internal" / "mempatch" / "monster_runtime.go").read_text(encoding="utf-8")
items = re.findall(r'\{(0x[0-9a-f]+), \[\]byte\{([^}]+)\}\}', source)
items += [("0x146e922e0", "0x48,0x89,0x6c,0x24,0x20"), ("0x147220fe6", "0xf2,0x0f,0x5f,0x05,0x32,0x6f,0x8d,0x04")]
lines = ["static void install_fingerprints(void) {"]
for i, (va, data) in enumerate(items):
    lines.extend([f"const unsigned char b{i}[] = {{{data}}};", f"reserve_at({va}ULL,b{i},sizeof(b{i}));"])
lines.append("}")
(CASE / "fingerprints.inc").write_text("\n".join(lines), encoding="ascii")
compiler = os.environ.get("DFO_DLL_CC", r"D:\115us\tools\dll-build\llvm-mingw-20260616-ucrt-x86_64\bin\x86_64-w64-mingw32-gcc.exe")
subprocess.run([compiler, "-O2", "-Wall", "-Wextra", "-Werror", "-static", "-I", str(CASE),
                str(ROOT / "native" / "tests" / "dll-host.c"), "-ldinput8", "-o", str(CASE / "DFO.exe")], check=True)

def atomic(path, value):
    tmp = path.with_suffix(path.suffix + ".tmp")
    tmp.write_text(json.dumps(value, ensure_ascii=False), encoding="utf-8")
    os.replace(tmp, path)

def await_state(predicate, seconds=8):
    deadline = time.monotonic() + seconds
    state = {}
    while time.monotonic() < deadline:
        try:
            state = json.loads(status_path.read_text(encoding="utf-8"))
            if predicate(state):
                return state
        except (FileNotFoundError, json.JSONDecodeError):
            pass
        time.sleep(0.05)
    raise AssertionError(f"DLL status timeout: {state}")

def read(address, size):
    b = ctypes.create_string_buffer(size)
    n = ctypes.c_size_t()
    if not kernel.ReadProcessMemory(handle, address, b, size, ctypes.byref(n)) or n.value != size:
        raise OSError(ctypes.get_last_error())
    return b.raw

def write(address, data):
    b = ctypes.create_string_buffer(data)
    n = ctypes.c_size_t()
    if not kernel.WriteProcessMemory(handle, address, b, len(data), ctypes.byref(n)) or n.value != len(data):
        raise OSError(ctypes.get_last_error())

def u64(address): return struct.unpack("<Q", read(address, 8))[0]
def i32(address): return struct.unpack("<i", read(address, 4))[0]
def hp(address): return (u64(address) ^ XOR) - 8
def native(address): return ((struct.unpack("<I", read(address, 4))[0] ^ 0x1F2A025C) - 4) & 0xffffffff

def audit(actor):
    resistance = u64(actor + 0x1978)
    return {
        "hp": [hp(actor + 0x2368 + i * 0xc38) for i in range(4)],
        "current": hp(actor + 0x5448),
        "stats": {hex(off): [native(actor + 0x2368 + i * 0xc38 + off) for i in range(4)]
                  for off in [0x2e0, 0x300, 0x348, 0x398, 0x3b8, 0x3a8, 0x3c8]},
        "wait": i32(actor + 0x75ac), "sight": i32(actor + 0x8dcc), "warlike": i32(actor + 0x8dc0),
        "cooldown": [i32(u64(actor + 0x8670) + i * 4) for i in range(2)],
        "resistance": [i32(actor + 0x1970), i32(resistance + 0x38), i32(resistance + 0x3c)],
        "progress": [i32(resistance + 0x40), i32(resistance + 0x44)],
    }

DIR.mkdir(exist_ok=True)
for name, dst in [("dinput8.dll", CASE / "dinput8.dll"), ("115us-difficulty.dll", DIR / "115us-difficulty.dll")]:
    shutil.copyfile(pathlib.Path(os.environ.get("DFO_DLL_TEST_ASSETS", str(ROOT / "gm" / "internal" / "dllbridge" / "assets"))) / name, dst)
config = {"schema": 1, "enabled": True, "root": str(CASE), "rulesPath": str(CASE / "rules.json"),
          "catalogPath": str(DIR / "catalog.json"), "revision": "start"}
atomic(DIR / "difficulty.json", config)
atomic(DIR / "catalog.json", {"version": "fixture", "dungeons": [{"id": 3, "minLevel": 1, "minLevelKnown": True}]})
rule = {"id": "fixture", "name": "DLL-21-fields", "enabled": True, "mode": "levels", "minLevel": 1,
        "maxLevel": 114, "hpMode": "custom", "percent": 10000}
for name in ["moveSpeed", "attackSpeed", "attack", "defense"]:
    rule[name + "Mode"] = "custom"
    rule[name + "Percent"] = 300
fields = ["hitRecovery", "attackWait", "skillCooldown", "sight", "warlike", "hitResistance",
          "hitResistanceIncreaseTime", "hitResistanceDecreaseTime"]
for name in fields:
    rule[name + "Mode"] = "custom"
    rule[name + "Percent"] = 200
    boss = "boss" + name[0].upper() + name[1:]
    rule[boss + "Mode"] = "custom"
    rule[boss + "Percent"] = 300
rules = {"schemaVersion": 1, "catalogVersion": "fixture", "rules": [rule]}
atomic(CASE / "rules.json", rules)
record = CASE / "fixture.json"
record.unlink(missing_ok=True)
process = subprocess.Popen([str(CASE / "DFO.exe"), str(record)], cwd=CASE, creationflags=subprocess.CREATE_NO_WINDOW)
handle = None
report = {"synthetic": True, "tests": []}
try:
    deadline = time.monotonic() + 5
    while not record.exists() and time.monotonic() < deadline:
        if process.poll() is not None: raise AssertionError(f"fixture exited: {process.returncode}")
        time.sleep(0.05)
    info = json.loads(record.read_text())
    assert info["directInputResult"] == 0, info
    handle = kernel.OpenProcess(0x38, 0, process.pid)
    if not handle: raise OSError(ctypes.get_last_error())
    status_path = DIR / f"status-{process.pid}.json"
    state = await_state(lambda s: s.get("attached") and s.get("monsters") == 2 and not s.get("lastError"))
    small, boss = audit(info["small"]), audit(info["boss"])
    report["firstStatus"] = state
    report["smallApplied"], report["bossApplied"] = small, boss
    for a, rate in [(small, 2), (boss, 3)]:
        assert a["hp"] == [14300]*4 and a["current"] == 14300, a
        for off in [0x2e0, 0x300, 0x398, 0x3b8, 0x3a8, 0x3c8]: assert a["stats"][hex(off)] == [300]*4, a
        assert a["stats"]["0x348"] == [100*rate]*4, a
        assert a["wait"] == 1000//rate and a["sight"] == 1500*rate and a["warlike"] == 20*rate, a
        assert a["cooldown"] == [2000//rate, 0], a
        assert a["resistance"] == [20*rate, 1000*rate, 2000*rate] and a["progress"] == [7, 11], a
    report["tests"].append("自动加载，无GM，全部21项与小怪/BOSS分支")
    time.sleep(1)
    assert audit(info["small"]) == small and audit(info["boss"]) == boss
    report["tests"].append("持续运行不叠乘、不覆盖原生动态进度")
    # Link a third actor to exercise late-spawn discovery.
    write(info["tail"], struct.pack("<Q", info["newNode"]))
    await_state(lambda s: s.get("monsters") == 3 and not s.get("lastError"))
    assert audit(info["newActor"])["hp"] == [14300]*4
    report["tests"].append("新刷怪自动应用")
    # Injure one monster before changing max HP; the fraction must be preserved.
    write(info["small"]+0x5448, struct.pack("<Q", (7150+8)^XOR))
    rule["percent"] = 5000
    atomic(CASE / "rules.json", rules)
    deadline = time.monotonic()+5
    while hp(info["small"]+0x5448)!=3575 and time.monotonic()<deadline: time.sleep(0.05)
    assert audit(info["small"])["hp"] == [7150]*4 and hp(info["small"]+0x5448)==3575
    report["tests"].append("受伤后换倍率保留比例")
    config["enabled"], config["revision"] = False, "stop"
    atomic(DIR / "difficulty.json", config)
    await_state(lambda s: s.get("revision")=="stop" and s.get("restored") and not s.get("attached"))
    restored = audit(info["small"])
    assert restored["hp"] == [143]*4 and restored["current"] == 71, restored
    for a in [restored, audit(info["boss"]), audit(info["newActor"])]:
        assert all(v==[100]*4 for v in a["stats"].values()), a
        assert (a["wait"],a["sight"],a["warlike"]) == (1000,1500,20), a
        assert a["cooldown"]==[2000,0] and a["resistance"]==[20,1000,2000], a
    report["tests"].append("停用全部字段恢复、已受伤不回满")
    config["enabled"], config["revision"] = True, "restart"
    atomic(DIR / "difficulty.json", config)
    await_state(lambda s: s.get("revision")=="restart" and s.get("attached") and not s.get("lastError"))
    assert audit(info["small"])["hp"]==[7150]*4
    report["tests"].append("重新启用不叠乘")
    write(info["context"]+0x57ef58, struct.pack("<I", 9999))
    await_state(lambda s: s.get("dungeonId")==9999 and not s.get("lastError"))
    assert audit(info["small"])["hp"]==[143]*4 and audit(info["boss"])["wait"]==1000
    report["tests"].append("未知等级/未命中副本恢复原版")
    # Corrupt config must stop the worker rather than continue stale execution.
    (DIR / "difficulty.json").write_text("{", encoding="utf-8")
    await_state(lambda s: not s.get("attached") and s.get("restored") and s.get("lastError"))
    report["tests"].append("配置损坏停止接管并恢复")
    report["passed"] = True
finally:
    if handle: kernel.CloseHandle(handle)
    process.terminate()
    process.wait(timeout=5)
    atomic(CASE / "test-results.json", report)

# Exercise the real editor API's LoadLibrary path in an already-running fixture.
# Isolate LOCALAPPDATA so tests cannot change the user's remembered server path.
report["passed"] = False
configs = CASE / "server" / "work" / "dfo-lan" / "configs"
storage = CASE / "server" / "work" / "dfo-lan" / "runtime" / "storage"
configs.mkdir(parents=True, exist_ok=True)
storage.mkdir(parents=True, exist_ok=True)
atomic(configs / "dungeons.full.json", {"dungeons": {"3": {"id":3,"MinimumLevel":1,"BasisLevel":1,
       "script":{"path":"dungeon/fixture.dgn","cells":[]}}}})
atomic(CASE / "server" / "launcher.local.json", {"client_dir":str(CASE)})
atomic(storage / "dungeon-rules.json", rules)
(CASE / "dinput8.dll").unlink()
(DIR / "115us-difficulty.dll").unlink()
record.unlink()
process = subprocess.Popen([str(CASE / "DFO.exe"), str(record)], cwd=CASE, creationflags=subprocess.CREATE_NO_WINDOW)
editor = None
handle = None
try:
    deadline=time.monotonic()+5
    while not record.exists() and time.monotonic()<deadline: time.sleep(0.05)
    info=json.loads(record.read_text())
    handle=kernel.OpenProcess(0x38,0,process.pid)
    if not handle: raise OSError(ctypes.get_last_error())
    assert audit(info["small"])["hp"]==[143]*4
    status_path=DIR/f"status-{process.pid}.json"
    with socket.socket() as sock:
        sock.bind(("127.0.0.1",0)); port=sock.getsockname()[1]
    env=dict(os.environ);env["LOCALAPPDATA"]=str(CASE/"appdata")
    env["DFO_DLL_TEST_ROOT"]=str(CASE);env["DFO_DLL_TEST_PORT"]=str(port)
    def open_editor():
        return subprocess.Popen([str(ROOT/"bin"/"gmapi-dll-tests.exe"),"-test.run=^TestDLLControllerHarness$","-test.timeout=2m"],cwd=CASE,env=env,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,creationflags=subprocess.CREATE_NO_WINDOW)
    def call(method):
        request=urllib.request.Request(f"http://127.0.0.1:{port}/api",data=json.dumps({"method":method}).encode(),
                                       headers={"Content-Type":"application/json"})
        with urllib.request.urlopen(request,timeout=12) as response: value=json.load(response)
        if "error" in value: raise AssertionError(value)
        return value
    def wait_editor():
        deadline=time.monotonic()+5
        while time.monotonic()<deadline:
            try:return call("patch.liveStatus")
            except (OSError,urllib.error.URLError):time.sleep(0.05)
        raise AssertionError("editor startup timeout")
    editor=open_editor();wait_editor()
    started=call("patch.liveStart")
    assert started["attached"] and started["dllLoaded"] and started["autoLoad"],started
    assert audit(info["small"])["hp"]==[7150]*4
    report["tests"].append("已运行进程通过真实软件API加载DLL")
    editor.terminate();editor.wait(timeout=5);editor=None
    before=json.loads(status_path.read_text(encoding="utf-8"))["heartbeat"]
    time.sleep(0.6)
    state=json.loads(status_path.read_text(encoding="utf-8"))
    assert state["attached"] and state["heartbeat"]>before and audit(info["small"])["hp"]==[7150]*4
    report["tests"].append("关闭外部软件后DLL独立继续执行")
    editor=open_editor();reopened=wait_editor()
    assert reopened["attached"] and reopened["dllLoaded"],reopened
    assert audit(info["small"])["hp"]==[7150]*4
    stopped=call("patch.liveStop")
    assert not stopped["attached"] and not stopped["configEnabled"] and audit(info["small"])["hp"]==[143]*4,stopped
    report["tests"].append("重新打开识别已有DLL，停用确认恢复")
    # Uninstall rejects live games, then succeeds after the fixture has exited.
    try:
        call("patch.dllRemove")
        raise AssertionError("uninstall accepted a live process")
    except AssertionError as e:
        if "请先退出" not in str(e):raise
    process.terminate();process.wait(timeout=5)
    removed=call("patch.dllRemove")
    assert not removed["autoLoad"] and (storage/"dungeon-rules.json").exists(),removed
    report["tests"].append("运行时阻止卸载，退出后卸载且保留规则")
    report["passed"] = True
    print(json.dumps({"passed":True,"synthetic":True,"tests":report["tests"]},ensure_ascii=False,indent=2))
finally:
    if handle:kernel.CloseHandle(handle)
    if editor is not None:editor.terminate();editor.wait(timeout=5)
    if process.poll() is None:process.terminate();process.wait(timeout=5)
    atomic(CASE/"test-results.json",report)
