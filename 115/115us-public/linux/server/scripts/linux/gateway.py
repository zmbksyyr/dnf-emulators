#!/usr/bin/env python3
"""Candidate Linux launch adapter. Default prints a plan; --start executes it.
Requires the matching configs, native inner PVF and an explicitly chosen save.
Does not format disks, create accounts or initialize storage during planning.
"""
import argparse
import json
import os
import struct
from pathlib import Path

def plan(root, host):
    root = Path(root).resolve()
    home = Path("/home/dfo115").resolve()
    if not root.is_relative_to(home):
        raise ValueError("release must stay under /home/dfo115")
    if not root.is_relative_to(Path("/home")):
        raise ValueError("deployment must stay on the /home data mount")
    if not host:
        raise ValueError("explicit public advertised IPv4 is required")
    import ipaddress
    if ipaddress.ip_address(host).version != 4:
        raise ValueError("IPv4 required by current client contract")
    profile = json.loads((root / "configs/pvf-default.json").read_text(encoding="utf-8-sig"))
    fixture = root / "configs/fixtures/channelinfo.bin"
    responses = root / "configs/responses.linux.json"
    required_frames = [fixture]
    response_map = json.loads(responses.read_text(encoding="utf-8-sig"))
    expected_responses = {"1554": "precheck_ok.bin", "1": "login-normal22.bin",
                          "8": "characters_ok.bin", "684": "name_ok.bin"}
    if set(response_map) != set(expected_responses):
        raise ValueError("missing paired login response mapping")
    for opcode, filename in expected_responses.items():
        paired = Path(response_map[opcode])
        if not paired.is_absolute():
            paired = root / paired
        if paired.resolve() != (root / "configs/fixtures" / filename).resolve():
            raise ValueError("unexpected login response fixture: " + opcode)
        required_frames.append(paired)
    for frame_path in required_frames:
        frame = frame_path.read_bytes()
        if len(frame) < 16 or frame[0] > 1 or struct.unpack_from("<I", frame, 3)[0] != len(frame):
            raise ValueError("invalid or missing paired wire frame: " + str(frame_path))
    env = os.environ.copy()
    for key, value in profile["environment"].items():
        env.setdefault(key, str(value))
    env["DFO_PVF_ARCHIVE"] = str(root / "data/Script.inner.pvf")
    # Cache remains derived from the native PVF, keyed by archive and parser.
    # Bind to this exact executable as well, avoiding stale rules after updates.
    import hashlib
    env["DFO_PVF_CACHE_DIR"] = str(root / "runtime/pvf-cache")
    env["DFO_PVF_CACHE_IDENTITY"] = "linux-" + hashlib.sha256((root / "bin/wireprobe").read_bytes()).hexdigest()
    env["DFO_ADVERTISE_HOST"] = host
    env["DFO_EQUIPMENT_CATALOG"] = "pvf"
    env["DFO_ATTENDANCE_CALENDAR"] = str(root / "configs/attendance-calendar.json")
    # Paired launcher pins its wire decoder to UTF-8. Match the working
    # Windows launch configuration before emitting roster or town names.
    env.setdefault("DFO_WIRE_TEXT_UTF8", "1")
    if env["DFO_WIRE_TEXT_UTF8"] != "1":
        raise ValueError("paired UTF-8 client requires DFO_WIRE_TEXT_UTF8=1")
    env.setdefault("GOMEMLIMIT", "2GiB")
    env.setdefault("GOGC", "100")
    env["TMPDIR"] = str(home / "tmp")
    env["HOME"] = str(home)
    args = [str(root / "bin/wireprobe"),
            "-fixture", str(fixture),
            "-responses", str(responses),
            "-game-listen", "0.0.0.0:7101",
            "-advertise-host", host,
            "-output", str(home / "logs"),
            "-character-storage", str(home / "storage/local.json"),
            "-channel-refresh-config", str(root / "configs/channel.local35.json"),
            "-channel-identity",
            "-select-probe-config", str(root / "configs/select-world-probe.json"),
            "-entry-basic-probe",
            "-entry-addition-probe",
            "-town-entry-probe", str(root / "configs/town-entry-probe.json"),
            "-solo-party-bootstrap",
            "-loot-catalog", "pvf",
            "-equipment-catalog", "pvf",
            "-quest-equipment-catalog", "pvf"]
    # Native catalogs own content. Existing operator policies remain explicit.
    for flag, filename in (
        ("character-rules", "character-rules.odyssey-release.json"),
        ("progression-rules", "experience.compat90.json"),
        ("loot-rules", "drop.compat90.json"),
        ("bag-rules", "inventory.next29.json"),
        ("equipment-wear-rules", "equipment-wear.current35.json"),
        ("card-rules", "cards.compat90.json"),
        # This flag activates VaultService and the pre-town NOTI13 vault
        # initialization. Merely preparing the native vault catalog does not.
        ("vault-rules", "vault.generated.json"),
        ("account-options", "account-options.current35.json"),
        ("tutorial-routes", "tutorial-routes.current35.json"),
        ("tutorial-dungeons", "tutorial-dungeons.current36.json"),
    ):
        if not (root / "configs" / filename).is_file():
            raise ValueError("missing paired policy: " + filename)
        args += ["-" + flag, str(root / "configs" / filename)]
    return root, env, args

def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--root", default="/home/dfo115/current")
    p.add_argument("--advertise-host", required=True)
    p.add_argument("--start", action="store_true")
    args = p.parse_args()
    root, env, command = plan(args.root, args.advertise_host)
    if not args.start:
        print(json.dumps({"cwd": str(root), "argv": command,
                          "PVF": env["DFO_PVF_ARCHIVE"], "disk_cache": env["DFO_PVF_CACHE_DIR"]}, indent=2))
        return
    import shutil
    home = Path(env["HOME"])
    save = home / "storage/local.json"
    if not save.is_file():
        raise ValueError("explicit storage/local.json required; refusing an implicit empty save")
    config = json.loads(save.read_text(encoding="utf-8-sig"))
    database = Path(config["sqlite_path"]).resolve(strict=True)
    if not database.is_relative_to(home / "storage") or not database.is_file():
        raise ValueError("existing save must be under data-disk storage/")
    if shutil.disk_usage(database.parent).free < 8 * 1024 ** 3:
        raise ValueError("less than 8GiB free; review capacity before starting")
    if not Path(env["DFO_PVF_ARCHIVE"]).is_file():
        raise ValueError("matching native inner PVF required")
    os.chdir(root)
    os.execve(command[0], command, env)

if __name__ == "__main__":
    main()

