"""Compile exact US native guards from independent IDA and PE evidence.

The target EXE may contain other installed mods. Its caller-supplied identity
is recorded, while every bound prefix and the entire original skill vtable
must agree with the identified IDA source. This tool never writes the EXE.
"""
import argparse
import hashlib
import json
import struct
from pathlib import Path


class PE:
    def __init__(self, data):
        self.data = data
        if data[:2] != b"MZ":
            raise ValueError("not a PE")
        pe = struct.unpack_from("<I", data, 0x3c)[0]
        if data[pe:pe + 4] != b"PE\0\0":
            raise ValueError("invalid PE signature")
        machine, count = struct.unpack_from("<HH", data, pe + 4)
        opt_size = struct.unpack_from("<H", data, pe + 20)[0]
        opt = pe + 24
        if machine != 0x8664 or struct.unpack_from("<H", data, opt)[0] != 0x20b:
            raise ValueError("expected x64 PE32+")
        self.base = struct.unpack_from("<Q", data, opt + 24)[0]
        self.image_size = struct.unpack_from("<I", data, opt + 56)[0]
        self.sections = []
        for i in range(count):
            at = opt + opt_size + i * 40
            vsize, rva, raw_size, raw = struct.unpack_from("<IIII", data, at + 8)
            flags = struct.unpack_from("<I", data, at + 36)[0]
            self.sections.append((rva, min(vsize, raw_size), raw, flags))

    def read(self, va, size, executable=False):
        rva = va - self.base
        for start, length, raw, flags in self.sections:
            if start <= rva and rva + size <= start + length:
                if executable and not flags & 0x20000000:
                    raise ValueError(f"non-executable function {va:#x}")
                out = self.data[raw + rva - start:raw + rva - start + size]
                if len(out) == size:
                    return out
        raise ValueError(f"unmapped PE region {va:#x}+{size}")


def compile_guards(exe, evidence, mapping, expected_hash):
    data = exe.read_bytes()
    digest = hashlib.sha256(data).hexdigest()
    if digest != expected_hash.lower():
        raise ValueError("target EXE SHA256 changed")
    pe = PE(data)
    base = int(mapping["imageBase"], 0)
    if pe.base != base:
        raise ValueError("image base differs")
    indexes = []
    for path in sorted(evidence.glob("*/functions.json")):
        identity = json.loads((path.parent / "identity.json").read_text(encoding="utf-8"))
        if identity.get("sha256") == mapping["idaSourceSHA256"]:
            indexes.append((path, json.loads(path.read_text(encoding="utf-8"))))
    guards = []
    for name, value in mapping["entries"].items():
        address = int(value, 0)
        found = []
        for path, rows in indexes:
            for row in rows:
                if int(row["ea"], 0) == address and int(row.get("function_start", "0"), 0) == address:
                    before = bytes.fromhex(row.get("bytes", ""))
                    # Some native getters are seven-byte functions. Keep the
                    # >=8-byte runtime gate by including independently
                    # exported adjacent bytes, rather than weakening it.
                    if 0 < len(before) < 8 and name in mapping.get("shortGuardEvidence", {}):
                        region = evidence / mapping["shortGuardEvidence"][name]
                        region_identity = json.loads((region.parent / "identity.json").read_text(encoding="utf-8"))
                        exact = region.read_bytes()
                        if region_identity.get("sha256") != mapping["idaSourceSHA256"] or \
                                region.stem.lower() != hex(address).lower() or len(exact) != 32 or not exact.startswith(before):
                            raise ValueError(f"invalid short-function guard evidence: {name}")
                        before = exact
                    if len(before) >= 8:
                        found.append((path.relative_to(evidence).as_posix(), before))
        if not found or len({b for _, b in found}) != 1:
            raise ValueError(f"missing/conflicting IDA instruction bytes: {name} {value}")
        before = found[0][1]
        if pe.read(address, len(before), executable=True) != before:
            raise ValueError(f"target EXE disagrees with IDA: {name} {value}")
        guards.append({"entry": name, "rva": address - base, "before": before.hex(),
                       "evidence": [p for p, _ in found]})
    table = int(mapping["genericVtable"], 0)
    raw = pe.read(table - 8, 317 * 8)
    original = (evidence / "skill-vtable-v22" / "0x14A7C11C8.bin").read_bytes()
    if raw != original:
        raise ValueError("full skill vtable/RTTI differs from IDA")
    values = struct.unpack("<317Q", raw)
    if any(not base <= v < base + pe.image_size for v in values):
        raise ValueError("skill vtable contains a pointer outside image")
    hooks = []
    for name, hook in mapping.get("pointerHooks", {}).items():
        address = int(hook["address"], 0)
        target = int(mapping["entries"][hook["entry"]], 0)
        region = evidence / hook["evidence"]
        identity = json.loads((region.parent / "identity.json").read_text(encoding="utf-8"))
        raw = region.read_bytes()
        if identity.get("sha256") != mapping["idaSourceSHA256"] or region.stem.lower() != hex(address).lower() or \
                raw != struct.pack("<Q", target) or pe.read(address, 8) != raw:
            raise ValueError(f"pointer hook differs from independent IDA evidence: {name}")
        hooks.append({"name": name, "rva": address-base, "entry": hook["entry"], "evidence": hook["evidence"]})
    return {"exeSHA256": digest, "idaSourceSHA256": mapping["idaSourceSHA256"],
            "imageSize": pe.image_size, "guards": guards,
            "vtableRVA": table - base, "vtableEntries": [v - base for v in values], "pointerHooks": hooks}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--exe", type=Path, required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--expected-exe-sha256", required=True)
    parser.add_argument("--map", type=Path, default=Path(__file__).with_name("native-map.json"))
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    mapping = json.loads(args.map.read_text(encoding="utf-8"))
    result = compile_guards(args.exe, args.evidence, mapping, args.expected_exe_sha256)
    lines = ["// Generated only after PE/IDA exact-byte agreement.", "#pragma once",
             '#include "native_abi.h"', "namespace fi115::abi::generated {",
             "inline constexpr Guard guards[] = {"]
    for guard in result["guards"]:
        before = bytes.fromhex(guard["before"])
        values = ",".join(f"0x{x:02x}" for x in before)
        lines.append(f"    {{Entry::{guard['entry']},0x{guard['rva']:x},{{{values}}},{len(before)}}},")
    lines += ["};", f"inline constexpr std::uint32_t vtable_rva = 0x{result['vtableRVA']:x};",
              "inline constexpr std::uint32_t vtable_entries[] = {"]
    lines.extend("    " + ",".join(f"0x{v:x}" for v in result["vtableEntries"][i:i + 8]) + ","
                 for i in range(0, 317, 8))
    lines += ["};"]
    for hook in result["pointerHooks"]:
        lines.append(f"inline constexpr std::uint32_t {hook['name']}_slot_rva = 0x{hook['rva']:x};")
    lines += ["}", ""]
    args.output.mkdir(parents=True, exist_ok=False)
    (args.output / "bindings.generated.h").write_text("\n".join(lines), encoding="utf-8")
    (args.output / "bindings.json").write_text(json.dumps(result, indent=2), encoding="utf-8")
    print(f"verified {len(result['guards'])} function guards and 317 vtable/RTTI entries")


if __name__ == "__main__":
    main()
