"""Reproduce the two V34 UI changes in a new staging directory. No installation."""
from hashlib import sha256
from pathlib import Path
import argparse

def transform(source, old_digest, new_digest, changes):
    data = bytearray(source.read_bytes())
    if sha256(data).hexdigest() != old_digest:
        raise ValueError(f"Unexpected input version: {source}")
    for pos, before, after in sorted(changes, reverse=True):
        if data[pos:pos+len(before)] != before:
            raise ValueError(f"Unexpected UI value at {pos} in {source}")
        data[pos:pos+len(before)] = after
    if sha256(data).hexdigest() != new_digest:
        raise ValueError(f"Unexpected output version for {source}")
    return data

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("original_exe", type=Path)
    parser.add_argument("original_xui", type=Path)
    parser.add_argument("stage", type=Path)
    args = parser.parse_args()
    # Equipment and avatar socket success both select tab [1, 1].
    tabs = []
    for offset in (0x302D073, 0x302CDBC):
        tabs.extend([(offset, bytes.fromhex("897dc8"), bytes.fromhex("8b45c8")),
                     (offset+9, bytes.fromhex("893a"), bytes.fromhex("8902"))])
    exe = transform(args.original_exe,
        "42f6a720ebce7df8c3ecc9e88ef3162827b2971436b2978112afb5b819cac714",
        "e97ff096821bd3a84132951b93bc926c3c9fec073ee24dd5f0a1db1d301e7880", tabs)
    # TeleportBtn8 checks the per-session quest snapshot. Keep the XUI length.
    menu = transform(args.original_xui,
        "d8d58e4ddb0c05679fb4962976233384320ab348833c7aff27c4af89af8e3ab3",
        "fd4a232cfb7964b2539ce34ae96a28071e123964dd33ff164a332d852d9ca527",
        [(8635, b"0", b"29998"), (647, b"    ", b"")])
    args.stage.mkdir(exist_ok=False)
    (args.stage / "DNF.exe").write_bytes(exe)
    (args.stage / "warpgate.xui").write_bytes(menu)

if __name__ == "__main__":
    main()
