"""Resource regression: build, native checksum and optional original-pack vectors.

Run with a client ImagePacks2 directory to validate against original native packs.
Writes generated fixtures only to dist; never changes the supplied client.
"""
import sys
sys.dont_write_bytecode = True
from pathlib import Path
import hashlib
import struct
from beast_hud_assets import build, validate_native_index

r = Path(__file__).resolve().parents[1]
npk = build(r / 'dist/ImagePacks2/z_115us_beast_controls.NPK').read_bytes()
validate_native_index(npk)
for broken in [npk[:284] + npk[316:], npk[:284] + bytes(32) + npk[316:]]:
    try:
        validate_native_index(broken)
    except AssertionError:
        pass
    else:
        raise AssertionError('missing/corrupt native checksum was accepted')
if len(sys.argv) > 1:
    for name, expected in [
        ('sprite_interface.NPK', '42b9b00fb2c9a2c12b60146e5e86a8089f1d1db8c6c5b17d5d549674d0a389bc'),
        ('sprite_interface2.NPK', '8f05c8b382ff81909f86f70e86d772a1167c208bc0220b907e09521b387a61e9'),
        ('sprite_item.NPK', '0d97e7fb32541e46ca486d0338510f8ffbc3b1c5015fa30811fc4d14f3e20a4b'),
    ]:
        with (Path(sys.argv[1]) / name).open('rb') as f:
            header = f.read(20)
            end = 20 + struct.unpack_from('<I', header, 16)[0] * 264
            index = header + f.read(end - 20)
            stored = f.read(32)
        assert stored.hex() == expected
        assert hashlib.sha256(index[:end // 17 * 17]).digest() == stored
    print('3 original NPK checksum vectors match the native 14701F130 contract')
print('24 frames valid; missing/corrupt checksum rejected; payload begins after checksum')
