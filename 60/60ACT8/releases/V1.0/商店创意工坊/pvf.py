"""ACT8 Script.pvf 读写器（Classic 内层加密格式，字节级无损往返）。

文件布局（小端）：
    u32 guidLen; char guid[guidLen];
    u32 d4; u32 treeLen; u32 treeKey; u32 fileCount;
    byte tree[treeLen];     # 每个 u32: ROR6(x ^ treeKey)
    byte body[...];         # 每条目 data 补齐 4 字节, 每个 u32: ROR6(x ^ checksum)

目录树条目（顺序即 body 顺序）：
    u32 number; u32 pathLen; char path[pathLen]; u32 len; u32 crc; u32 offset
    crc = CRC32(padded_body, seed=number)
    CRC32(tree_plain, seed=fileCount) == treeKey

重建策略：未改动的条目直接搬运原始密文（保留原始 padding 与 crc），
只对改动过的条目重新编码/重新算 crc，因此往返字节级一致。
"""
from __future__ import annotations

import os
import struct
import zlib
from typing import Dict, List, Optional

import numpy as np

MASK = 0xFFFFFFFF
_U32 = "<u4"


def ror6(v: int) -> int:
    v &= MASK
    return ((v >> 6) | (v << 26)) & MASK


def rol6(v: int) -> int:
    v &= MASK
    return ((v << 6) | (v >> 26)) & MASK



def djb2_path_hash(path_bytes: bytes) -> int:
    """目录树条目的 number = djb2(小写路径 + NUL)，有符号字节。与客户端/pvf_guid_codec 一致。"""
    h = 5381
    for c in path_bytes.lower() + b"\x00":
        sc = c if c < 128 else c - 256
        h = (h * 33 + sc) & 0xFFFFFFFF
    return h


class Entry:
    __slots__ = ("number", "path", "path_raw", "length", "crc", "offset", "_data", "dirty")

    def __init__(self, number, path, path_raw, length, crc, offset):
        self.number = number
        self.path = path
        self.path_raw = path_raw
        self.length = length
        self.crc = crc
        self.offset = offset
        self._data: Optional[bytes] = None
        self.dirty = False

    def padded(self) -> int:
        return (self.length + 3) & ~3


class Pvf:
    def __init__(self, path: str):
        self.path = path
        with open(path, "rb") as f:
            raw = f.read()
        self.raw = raw          # 原始密文缓存（用于未改动条目直接搬运）
        self._parse(raw)
        self._dirty_count = 0
        self._orig_pad_cache: Dict[int, bytes] = {}

    # ------------------------------------------------------------------ parse
    def _parse(self, raw: bytes) -> None:
        guid_len = struct.unpack_from("<I", raw, 0)[0]
        if not (0 < guid_len <= 256):
            raise ValueError("不是标准 GUID 头 PVF（可能是 Citris AES 加密头，请先 --convert-pvf 转标准）")
        self.guid = raw[4:4 + guid_len].decode("ascii", "replace")
        cur = 4 + guid_len
        self.d4, self.tree_len, self.tree_key, self.file_count = struct.unpack_from("<IIII", raw, cur)
        cur += 16
        if self.tree_len == 0 or self.tree_len % 4 or cur + self.tree_len > len(raw):
            raise ValueError("目录树头非法")
        tree = bytearray(raw[cur:cur + self.tree_len])
        self.body_base = cur + self.tree_len

        words = np.frombuffer(tree, dtype="<u4")
        x = (words ^ np.uint32(self.tree_key)).astype(np.uint32)
        words[:] = (x >> np.uint32(6)) | (x << np.uint32(26))
        if zlib.crc32(tree, self.file_count) != self.tree_key:
            raise ValueError("目录树 CRC 不匹配：不是经典内层加密（可能是 0x81A79011 变体）")

        entries: List[Entry] = []
        tb = bytes(tree)
        tc = 0
        for _ in range(self.file_count):
            number, path_len = struct.unpack_from("<II", tb, tc)
            tc += 8
            path_raw = tb[tc:tc + path_len]
            path = path_raw.rstrip(b"\x00").decode("ascii", "replace")
            tc += path_len
            length, crc, offset = struct.unpack_from("<III", tb, tc)
            tc += 12
            entries.append(Entry(number, path, path_raw, length, crc, offset))
        self.entries = entries
        self.by_path = {e.path.lower().replace("\\", "/"): e for e in entries}

    # ------------------------------------------------------------------- read
    def _decode(self, e: Entry) -> bytes:
        if e._data is not None:
            return e._data
        padded = e.padded()
        start = self.body_base + e.offset
        chunk = self.raw[start:start + padded]
        if len(chunk) != padded:
            raise ValueError(f"条目正文越界: {e.path}")
        w = np.frombuffer(chunk, dtype="<u4")
        x = (w ^ np.uint32(e.crc)).astype(np.uint32)
        plain = ((x >> np.uint32(6)) | (x << np.uint32(26))).astype("<u4").tobytes()
        if zlib.crc32(plain, e.number) != e.crc:
            raise ValueError(f"条目 CRC 不匹配: {e.path}")
        e._data = plain[:e.length]
        return e._data

    def get(self, virtual_path: str) -> Optional[Entry]:
        return self.by_path.get(virtual_path.lower().replace("\\", "/").lstrip("/"))

    def read_bytes(self, virtual_path: str) -> bytes:
        e = self.get(virtual_path)
        return b"" if e is None else self._decode(e)

    def read_text(self, virtual_path: str, enc: str = "cp949") -> str:
        return self.read_bytes(virtual_path).decode(enc, "replace")

    # ------------------------------------------------------------------ write
    def set_bytes(self, virtual_path: str, data: bytes) -> Entry:
        e = self.get(virtual_path)
        if e is None:
            raise KeyError(virtual_path)
        if e._data is None:
            self._decode(e)
        if data != e._data:
            e._data = bytes(data)
            e.length = len(e._data)
            e.dirty = True
            self._dirty_count += 1
        return e

    def set_text(self, virtual_path: str, text: str, enc: str = "gbk") -> Entry:
        try:
            data = text.encode(enc)
        except UnicodeEncodeError:
            data = text.encode("gb18030", "replace")
        return self.set_bytes(virtual_path, data)


    def refresh_header_from_raw(self) -> None:
        """raw 被整体替换后，重读头部字段（body_base/tree_len/tree_key/file_count/d4）。
        不刷新的话，同一进程里第二次 to_bytes() 会按旧 body_base 取未改动条目的密文 —— 会写坏 PVF。"""
        guid_len = struct.unpack_from("<I", self.raw, 0)[0]
        cur = 4 + guid_len
        self.d4, self.tree_len, self.tree_key, self.file_count = struct.unpack_from("<IIII", self.raw, cur)
        self.body_base = cur + 16 + self.tree_len

    def verify_sample(self, sample: int = 64) -> tuple:
        """抽检若干条目（首尾 + 随机）能否通过 CRC 解码；返回 (ok, msg)。"""
        import random
        n = len(self.entries)
        if n == 0:
            return True, "empty"
        idx = set(range(min(8, n))) | set(range(max(0, n - 8), n)) | set(random.sample(range(n), min(sample, n)))
        bad = 0
        for i in idx:
            e = self.entries[i]
            old = e._data
            e._data = None
            try:
                self._decode(e)
            except Exception:
                bad += 1
            finally:
                e._data = old
        return (bad == 0), f"sampled={len(idx)} bad={bad}"

    # ------------------------------------------------------------------- add
    def add_file(self, virtual_path: str, data: bytes) -> Entry:
        """新增一条 PVF 文件（number = djb2(path)，按 number 升序插入目录树）。"""
        import bisect
        norm = virtual_path.lower().replace("\\", "/").lstrip("/")
        if norm in self.by_path:
            raise KeyError(f"条目已存在: {norm}")
        pb = norm.encode("cp949")
        nh = djb2_path_hash(pb)
        e = Entry(nh, norm, pb, len(data), 0, 0)
        e._data = bytes(data)
        e.dirty = True
        keys = [(x.number, x.path_raw) for x in self.entries]
        pos = bisect.bisect_right(keys, (nh, pb))
        self.entries.insert(pos, e)
        self.by_path[norm] = e
        self.file_count = len(self.entries)
        self._dirty_count += 1
        return e


    # ---------------------------------------------------------------- rebuild
    def to_bytes(self) -> bytes:
        n = len(self.entries)
        body_parts: List[bytes] = []
        tree = bytearray()
        off = 0
        for e in self.entries:
            if e.dirty:
                padded_len = e.padded()
                block = e._data + b"\x00" * (padded_len - len(e._data))
                crc = zlib.crc32(block, e.number)
                w = np.frombuffer(block, dtype="<u4").astype(np.uint32)
                enc = ((w << np.uint32(6)) | (w >> np.uint32(26))) ^ np.uint32(crc)
                blob = enc.astype("<u4").tobytes()
                e.crc = crc
            else:
                padded_len = e.padded()
                blob = self.raw[self.body_base + e.offset: self.body_base + e.offset + padded_len]
            tree += struct.pack("<II", e.number, len(e.path_raw)) + e.path_raw
            tree += struct.pack("<III", e.length, e.crc, off)
            body_parts.append(blob)
            off += padded_len
            e.offset = off - padded_len
        while len(tree) % 4:
            tree.append(0)
        tree_key = zlib.crc32(bytes(tree), self.file_count)
        tw = np.frombuffer(bytes(tree), dtype="<u4").astype(np.uint32)
        enc_tree = (((tw << np.uint32(6)) | (tw >> np.uint32(26))) ^ np.uint32(tree_key)).astype("<u4").tobytes()
        guid = self.guid.encode("ascii")
        head = struct.pack("<I", len(guid)) + guid + struct.pack(
            "<IIII", self.d4, len(enc_tree), tree_key, self.file_count)
        return head + enc_tree + b"".join(body_parts)

    def save(self, path: str, backup: bool = True) -> None:
        if backup and os.path.exists(path):
            bak = path + ".bak_shopstudio"
            if not os.path.exists(bak):
                with open(bak, "wb") as f:
                    f.write(self.raw)
        blob = self.to_bytes()
        tmp = path + ".new"
        with open(tmp, "wb") as f:
            f.write(blob)
        os.replace(tmp, path)

    # --------------------------------------------------------------- validate
    @staticmethod
    def load_bytes(blob: bytes) -> "Pvf":
        obj = Pvf.__new__(Pvf)
        obj.path = "<memory>"
        obj.raw = blob
        obj._parse(blob)
        obj._dirty_count = 0
        obj._orig_pad_cache = {}
        return obj
