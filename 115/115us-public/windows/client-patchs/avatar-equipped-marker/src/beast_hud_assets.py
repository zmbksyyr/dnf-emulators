"""Build the original HUD artwork as an ordinary IMG v2 / NPK resource.

Only writes the requested output. The source header stores premultiplied BGRA;
IMG stores straight BGRA. Native pack loading/drawing still needs live validation.
"""
from pathlib import Path
import re
import struct
import zlib
import hashlib

NAME = b'sprite/interface2/115us/beast_controls.img'
KEY = (b'puchikon@neople dungeon and fighter ' + b'DNF' * 100)[:255] + b'\0'


def build(output: Path) -> Path:
    source = Path(__file__).with_name('beast_button_pixels.h').read_text()
    body = source.split('={', 1)[1].split('};', 1)[0]
    pixels = bytes(map(int, re.findall(r'\d+', body)))
    assert len(pixels) == 24 * 28 * 28 * 4
    straight = bytearray(pixels)
    for pos in range(0, len(pixels), 4):
        alpha = pixels[pos + 3]
        for c in range(3):
            value = pixels[pos + c]
            assert value <= alpha, 'source must be premultiplied'
            straight[pos + c] = (value * 255 + alpha // 2) // alpha if alpha else 0
            assert abs((straight[pos + c] * alpha + 127) // 255 - value) <= 1
    stride = 28 * 28 * 4
    frames = [bytes(straight[i:i + stride]) for i in range(0, len(straight), stride)]
    compressed = [zlib.compress(frame, 9) for frame in frames]
    records = b''.join(struct.pack('<9I', 16, 6, 28, 28, len(frame), 0, 0, 28, 28)
                       for frame in compressed)
    img = b'Neople Img File\0' + struct.pack('<4I', len(records), 0, 2, len(frames))
    img += records + b''.join(compressed)
    name = bytes(a ^ b for a, b in zip(NAME.ljust(256, b'\0'), KEY))
    # 14701F130 requires SHA-256 over floor(index_size / 17) * 17 bytes,
    # stored immediately after the index. Payload offsets include these 32 bytes.
    index = b'NeoplePack_Bill\0' + struct.pack('<3I', 1, 316, len(img)) + name
    checksum = hashlib.sha256(index[:len(index) // 17 * 17]).digest()
    npk = index + checksum + img
    validate(npk, frames)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_bytes(npk)
    return output


def validate(npk: bytes, frames: list[bytes]) -> None:
    assert npk[:16] == b'NeoplePack_Bill\0'
    count, offset, length = struct.unpack_from('<3I', npk, 16)
    assert count == 1 and offset + length == len(npk)
    validate_native_index(npk)
    assert bytes(a ^ b for a, b in zip(npk[28:284], KEY)).split(b'\0')[0] == NAME
    img = npk[offset:]
    assert img[:16] == b'Neople Img File\0'
    index_size, reserved, version, count = struct.unpack_from('<4I', img, 16)
    assert (index_size, reserved, version, count) == (24 * 36, 0, 2, 24)
    pos = 32 + index_size
    for i, frame in enumerate(frames):
        fmt, compression, w, h, size, x, y, cw, ch = struct.unpack_from('<9I', img, 32 + i * 36)
        assert (fmt, compression, w, h, x, y, cw, ch) == (16, 6, 28, 28, 0, 0, 28, 28)
        assert zlib.decompress(img[pos:pos + size]) == frame
        pos += size
    assert pos == len(img)


def validate_native_index(npk: bytes) -> None:
    assert npk[:16] == b'NeoplePack_Bill\0'
    count = struct.unpack_from('<I', npk, 16)[0]
    index_end = 20 + 264 * count
    assert count > 0 and index_end + 32 <= len(npk)
    assert npk[index_end:index_end + 32] == hashlib.sha256(npk[:index_end // 17 * 17]).digest(), 'native NPK index checksum mismatch'
    for i in range(count):
        offset, size = struct.unpack_from('<II', npk, 20 + i * 264)
        assert offset >= index_end + 32 and offset + size <= len(npk)


if __name__ == '__main__':
    path = build(Path(__file__).resolve().parents[1] / 'dist/ImagePacks2/z_115us_beast_controls.NPK')
    print(f'24 frames validated: {path} ({path.stat().st_size} bytes)')
