"""Stage V34 Blade changes from original exported binary scripts, without installing them."""
import argparse
import hashlib
import json
from pathlib import Path
import struct

TOKEN = struct.Struct("<Bi")
SET_ID = 14999


def patch(path, rows, ids):
    def after(tag):
        return rows.index((3, tag)) + 1

    if path.endswith(".evt"):
        # Replace only empty condition pairs. The server counts the completed chapters.
        empty = [(3, 86680628), (3, 86680670)]
        for _ in range(27):
            pos = next(i for i in range(len(rows)) if rows[i:i+2] == empty)
            del rows[pos:pos+2]
        for area, text in enumerate((29586848, 29587910, 29588986), 1):
            rows[-1:-1] = [
                (3, 67009520), (3, 7070), (0, area), (3, 13073032), (0, 71+area),
                (3, 1754160), (8, text), (3, 86680566), (0, 45 if area == 1 else 50),
                (0, 0), (0, 400330380+area), (0, 1), (3, 86680596),
                *empty, (3, 85524406), (6, 86680714), (3, 85985040),
            ]
    elif path.endswith(".equ"):
        pos = after(4036) + 1
        rows[pos:pos] = [(3, 783730), (0, SET_ID)]
        pos = after(5680) + 1
        rows[pos:pos] = [(3, 1656578), (6, 1656628)]
    elif path.endswith(".etc"):
        # Use a five-piece threshold with no stat bonus for the activity set.
        ref = rows.index((0, 14305))
        empty = rows.index((0, 11003))
        pos = rows.index((3, 245723500), rows.index((0, 14919))) + 1
        rows[pos:pos] = [rows[ref-1], (0, SET_ID), rows[empty+1], rows[ref+2], *rows[ref+7:ref+28]]
    elif path.endswith(".co"):
        ref = rows.index((0, 14305))
        pos = rows.index((3, 44419112), rows.index((0, 14919))) + 1
        rows[pos:pos] = [*rows[ref-2:ref], (0, SET_ID), *rows[ref+1:ref+4],
                         *((0, item) for item in ids), *rows[-2:]]
    elif path.endswith("(3,2)normal.map"):
        rows[73:75] = [(0, 156), (0, 235)]
    else:
        gates = {
            "grozny14.map": (282, 502, 853, 221, 1033, 191, 135, 358),
            "grozny16.map": (25, 267, 541, 515, 784, 139, 733, 485),
        }
        pos = after(221576952)
        rows[pos:pos+8] = [(0, value) for value in gates[Path(path).name]]
    return b"".join(TOKEN.pack(*entry) for entry in rows)


def stage(source, output):
    manifest = json.loads(Path(__file__).with_name("blade_v34.json").read_text(encoding="utf-8"))
    ids = sorted(int(Path(k).stem.removeprefix("chn_")) for k in manifest if k.endswith(".equ"))
    if len(set(ids)) != 80 or len(manifest) != 86:
        raise ValueError("Incomplete V34 Blade manifest")
    pending = {}
    for name, (before, after) in manifest.items():
        if Path(name).anchor or ".." in Path(name).parts:
            raise ValueError(name)
        raw = (source / name).read_bytes()
        if hashlib.sha256(raw).hexdigest() != before:
            raise ValueError("Unexpected V34 source file " + name)
        updated = patch(name, list(TOKEN.iter_unpack(raw)), ids)
        if hashlib.sha256(updated).hexdigest() != after:
            raise ValueError("Unexpected V34 output file " + name)
        pending[name] = updated
    output.mkdir(parents=True, exist_ok=False)
    for name, content in pending.items():
        dest = output / name
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(content)
    print(f"Verified and staged {len(pending)} Blade scripts")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    stage(args.source, args.output)
