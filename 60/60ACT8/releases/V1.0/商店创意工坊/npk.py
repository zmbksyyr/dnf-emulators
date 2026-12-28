"""NeoplePack_Bill (.NPK) 读写器。

布局：
    char  sign[16]  = "NeoplePack_Bill\\0"
    u32   count
    Entry[count]:  u32 offset; u32 size; u8 name[256] (XOR key 见下)
    body: 各条目的原始字节（不做整体异或）

名称 256 字节 XOR 密钥：`"puchikon@neople dungeon and fighter "` + 循环 `"DNF"` 到 255 字节 + 末尾 0x00。
"""
from __future__ import annotations

import os
import struct
from typing import Dict, List, Optional

SIGN = b"NeoplePack_Bill\x00"
ENTRY_SIZE = 264


def _build_key() -> bytes:
    prefix = b"puchikon@neople dungeon and fighter "
    k = bytearray(256)
    k[:len(prefix)] = prefix
    i = len(prefix)
    while i < 255:
        k[i] = b"DNF"[(i - len(prefix)) % 3]
        i += 1
    k[255] = 0
    return bytes(k)


NPK_KEY = _build_key()


def _xor_name(raw: bytes) -> str:
    dec = bytes(b ^ NPK_KEY[i] for i, b in enumerate(raw))
    return dec.split(b"\x00", 1)[0].decode("utf-8", "replace")


def encode_name(name: str) -> bytes:
    b = name.encode("utf-8")[:255]
    buf = bytearray(256)
    buf[:len(b)] = b
    for i in range(256):
        buf[i] ^= NPK_KEY[i]
    return bytes(buf)


class NpkEntry:
    __slots__ = ("offset", "size", "name", "raw_name", "pending")

    def __init__(self, offset, size, name, raw_name):
        self.offset = offset
        self.size = size
        self.name = name
        self.raw_name = raw_name
        self.pending: Optional[bytes] = None


class Npk:
    def __init__(self, path: str):
        self.path = path
        with open(path, "rb") as f:
            raw = f.read()
        self.raw = raw
        if raw[:16] != SIGN:
            raise ValueError(f"不是 NeoplePack_Bill NPK: {path}")
        (self.count,) = struct.unpack_from("<I", raw, 16)
        self.data_base = 20 + self.count * ENTRY_SIZE
        self.entries: List[NpkEntry] = []
        for i in range(self.count):
            off = 20 + i * ENTRY_SIZE
            offset, size = struct.unpack_from("<II", raw, off)
            rn = raw[off + 8: off + 264]
            name = _xor_name(rn)
            if not name or "." not in name:
                # 旧式明文名（以 NUL 结尾）
                name = rn.split(b"\x00", 1)[0].decode("ascii", "replace")
            self.entries.append(NpkEntry(offset, size, name.replace("\\", "/").lower(), rn))
        self.by_name: Dict[str, NpkEntry] = {e.name: e for e in self.entries}
        first = min((e.offset for e in self.entries), default=self.data_base)
        self.gap = raw[self.data_base:first] if first >= self.data_base else b""

    def _key(self, name: str) -> str:
        return name.lower().replace("\\", "/").lstrip("/")

    def has(self, name: str) -> bool:
        return self._key(name) in self.by_name

    def read(self, name: str) -> bytes:
        e = self.by_name.get(self._key(name))
        if e is None:
            raise KeyError(name)
        if e.pending is not None:
            return e.pending
        return self.raw[e.offset:e.offset + e.size]

    def replace(self, name: str, data: bytes) -> None:
        e = self.by_name.get(self._key(name))
        if e is None:
            raise KeyError(name)
        e.pending = bytes(data)
        e.size = len(e.pending)

    def to_bytes(self) -> bytes:
        header = SIGN + struct.pack("<I", self.count)
        index = bytearray()
        body = bytearray(self.gap)
        base = self.count * ENTRY_SIZE + 20
        for e in self.entries:
            blob = e.pending if e.pending is not None else self.raw[e.offset:e.offset + e.size]
            index += struct.pack("<II", base + len(body), len(blob)) + e.raw_name
            body += blob
        return bytes(header + index + body)

    def save(self, path: Optional[str] = None, backup: bool = True) -> None:
        p = path or self.path
        if backup and os.path.exists(p) and not os.path.exists(p + ".bak_shopstudio"):
            with open(p + ".bak_shopstudio", "wb") as f:
                f.write(self.raw)
        tmp = p + ".new"
        with open(tmp, "wb") as f:
            f.write(self.to_bytes())
        os.replace(tmp, p)
