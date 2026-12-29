#!/usr/bin/env python3
# Read-only PVF modern NKPI extractor (replicates internal/pvf Go parser).
import sys, os, mmap, struct, zlib, json, time

HEADER_SIZE = 0x30
FILE_ITEM_SIZE = 0x18
GROUP_ITEM_SIZE = 8
MAGIC = 0x69706B6E

def decrypt_protected_core(key: str, buf: bytearray, magic: int) -> None:
    if not key or not buf:
        return
    words = key.encode('utf-16-le')
    units = struct.unpack('<%dH' % (len(words)//2), words)
    if len(units) < 4:
        return
    size = len(buf)
    seed = (0x339E9711 * units[0] + 0x393 * (units[3] + 0x393 * (units[2] + 0x393 * units[1]))) & 0xFFFFFFFF
    quad = size >> 2
    tail = size - (quad << 2)
    off = 0
    for _ in range(quad):
        t1 = (0x343FD * seed + magic) & 0xFFFFFFFF
        seed = (0x343FD * t1 + magic) & 0xFFFFFFFF
        xor_key = ((t1 & 0xFFFF0000) + (seed >> 16)) & 0xFFFFFFFF
        v = struct.unpack_from('<I', buf, off)[0] ^ xor_key
        struct.pack_into('<I', buf, off, v)
        off += 4
    if tail:
        t1 = (0x343FD * seed + magic) & 0xFFFFFFFF
        t2 = (0x343FD * t1 + magic) & 0xFFFFFFFF
        final_key = ((t1 & 0xFFFF0000) + (t2 >> 16)) & 0xFFFFFFFF
        kb = struct.pack('<I', final_key)
        start = size - tail
        for i in range(tail):
            buf[start + i] ^= kb[i]

def decrypt_pstring_buffer(data: bytes, pos: int, key: str, xor_const: int):
    if pos + 8 > len(data):
        return None, pos
    encoded_size, encoded_original = struct.unpack_from('<II', data, pos)
    pos += 8
    enc_size = (encoded_size ^ xor_const) & 0xFFFFFFFF
    if enc_size == 0 or enc_size > 0x7FFFFFFF or pos + enc_size > len(data):
        raise RuntimeError(f'invalid pstring buffer size {enc_size}')
    buf = bytearray(data[pos:pos+enc_size])
    pos += enc_size
    decrypt_protected_core(key, buf, 0x269EC9)
    out = zlib.decompress(bytes(buf))
    return out, pos

class ModernPVF:
    def __init__(self, path: str):
        self.path = path
        self.f = open(path, 'rb')
        self.mm = mmap.mmap(self.f.fileno(), 0, access=mmap.ACCESS_READ)
        hdr = bytearray(self.mm[:HEADER_SIZE])
        decrypt_protected_core('iNfO', hdr, 0x269EC3)
        if struct.unpack_from('<I', hdr, 0)[0] != MAGIC:
            raise RuntimeError('not modern NKPI')
        self.header = bytes(hdr)
        self.file_count = struct.unpack_from('<i', hdr, 24)[0]
        self.body_size = struct.unpack_from('<i', hdr, 32)[0]
        self.group_count = struct.unpack_from('<i', hdr, 36)[0]
        self.hash_size = struct.unpack_from('<i', hdr, 40)[0]
        self.name_size = struct.unpack_from('<i', hdr, 44)[0]
        table_size = self.file_count * FILE_ITEM_SIZE
        group_size = self.group_count * GROUP_ITEM_SIZE
        self.hash_offset = HEADER_SIZE + table_size
        self.name_offset = self.hash_offset + self.hash_size
        self.group_offset = self.name_offset + self.name_size
        self.body_offset = self.group_offset + group_size
        t0 = time.time()
        names = bytes(self.mm[self.name_offset:self.group_offset])
        pos = 8
        self.strA, pos = decrypt_pstring_buffer(names, pos, 'stAs', 0xe7adf7ea)
        self.strW, pos = decrypt_pstring_buffer(names, pos, 'stWs', 0xb8dea7ac)
        self.strA = bytes(self.strA or b'')
        self.strW = bytes(self.strW or b'')
        # groups
        groups = bytearray(self.mm[self.group_offset:self.body_offset])
        decrypt_protected_core('Gidx', groups, 0x269EC3)
        self.groups = []
        prev = 0
        for i in range(self.group_count):
            comp, orig = struct.unpack_from('<ii', groups, i * GROUP_ITEM_SIZE)
            # comp is cumulative compressed end offset
            self.groups.append((prev, comp, orig))
            prev = comp
        self._chunk_cache = {}
        self._dir_cache = {}
        print(f'[pvf] opened {path} fileCount={self.file_count} groupCount={self.group_count} nameSize={self.name_size} strA={len(self.strA)} strW={len(self.strW)} init={time.time()-t0:.1f}s', file=sys.stderr)
    def resolve(self, off: int) -> str:
        if off < 0:
            return ''
        if off & 1:
            start = (off >> 1) * 2
            buf = self.strW
            end = start
            while end + 1 < len(buf) and (buf[end] != 0 or buf[end+1] != 0):
                end += 2
            return buf[start:end].decode('utf-16-le', errors='replace')
        start = off >> 1
        buf = self.strA
        if start < 0 or start >= len(buf):
            return ''
        end = buf.find(b'\x00', start)
        if end < 0:
            return ''
        raw = buf[start:end]
        try:
            return raw.decode('utf-8')
        except UnicodeDecodeError:
            return raw.decode('gb18030', errors='replace')
    def norm_dir(self, off: int) -> str:
        if off in self._dir_cache:
            return self._dir_cache[off]
        s = self.resolve(off).replace('\\', '/').strip()
        while s.startswith('./') or s.startswith('/'):
            s = s[2:] if s.startswith('./') else s[1:]
        s = s.rstrip('/')
        if s == '.':
            s = ''
        self._dir_cache[off] = s
        return s
    def scan_targets(self, wanted_paths=None, wanted_dirs=None, etc_names=None):
        wanted_paths = set(p.lower() for p in (wanted_paths or []))
        wanted_dirs = set(d.lower().strip('/') for d in (wanted_dirs or []))
        for p in wanted_paths:
            if '/' in p:
                wanted_dirs.add(p.rsplit('/', 1)[0])
        etc_names = set(n.lower() for n in (etc_names or []))
        found = {}
        t0 = time.time()
        mm = self.mm
        base = HEADER_SIZE
        for idx in range(self.file_count):
            off = base + idx * FILE_ITEM_SIZE
            name_off, path_off, chunk_idx, data_off, data_size, data_type = struct.unpack_from('<iiiiii', mm, off)
            d = self.norm_dir(path_off).lower()
            check = False
            if d == 'etc' and (not etc_names or True):
                check = True
            if d == 'list':
                check = True
            if d in wanted_dirs:
                check = True
            if not check:
                continue
            name = self.resolve(name_off).strip()
            full = f'{d}/{name}'.lstrip('/') if d else name
            key = full.lower()
            if key in wanted_paths or (d == 'etc' and key in etc_names) or (d == 'list' and name.lower() in ('stackable.lst', 'equipment.lst')):
                found[key] = (idx, full, chunk_idx, data_off, data_size, data_type)
                if len(found) >= len(wanted_paths) + 3 and wanted_paths:
                    pass
        print(f'[pvf] scan done found={len(found)} in {time.time()-t0:.1f}s', file=sys.stderr)
        return found
    def chunk(self, idx: int) -> bytes:
        if idx in self._chunk_cache:
            return self._chunk_cache[idx]
        prev, comp, orig = self.groups[idx]
        data = bytearray(self.mm[self.body_offset + prev:self.body_offset + comp])
        decrypt_protected_core('mAIn', data, 0x269EC3)
        out = zlib.decompress(bytes(data))
        self._chunk_cache[idx] = out
        return out
    def raw(self, rec) -> bytes:
        idx, full, chunk_idx, data_off, data_size, data_type = rec
        ch = self.chunk(chunk_idx)
        return ch[data_off:data_off+data_size]

if __name__ == '__main__':
    p = ModernPVF(sys.argv[1])
    cmd = sys.argv[2] if len(sys.argv) > 2 else 'probe'
    if cmd == 'extract':
        wanted = sys.argv[3:]
        found = p.scan_targets(wanted_paths=wanted)
        outdir = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'pvf-extract')
        os.makedirs(outdir, exist_ok=True)
        for key in wanted:
            rec = found.get(key.lower())
            if not rec:
                print('MISSING', key); continue
            raw = p.raw(rec)
            dt = rec[5]
            out = os.path.join(outdir, key.replace('/', '_'))
            if dt == 3:
                text = raw.decode('utf-16-le', errors='replace')
                with open(out + '.txt', 'w', encoding='utf-8', newline='\n') as w:
                    w.write(text)
            elif dt == 1:
                toks = []
                for off in range(0, len(raw), 5):
                    typ = raw[off]
                    val = struct.unpack_from('<i', raw, off + 1)[0]
                    t = {'type': typ, 'value': val}
                    if typ in (3, 6):
                        t['text'] = p.resolve(val)
                    elif typ == 8:
                        t['reference'] = p.resolve(val)
                    elif typ == 2:
                        t['number'] = struct.unpack('<f', struct.pack('<i', val))[0]
                    toks.append(t)
                with open(out + '.tokens.json', 'w', encoding='utf-8') as w:
                    json.dump(toks, w, ensure_ascii=False)
                # human text view
                with open(out + '.txt', 'w', encoding='utf-8', newline='\n') as w:
                    for t in toks:
                        if t['type'] == 3:
                            w.write('\n' + t.get('text', '') + '\n')
                        elif t['type'] == 6:
                            w.write('`' + t.get('text', '') + '` ')
                        elif t['type'] == 8:
                            w.write('<' + t.get('reference', '') + '> ')
                        elif t['type'] == 2:
                            w.write(f"{t.get('number', 0):.2f} ")
                        else:
                            w.write(str(t['value']) + ' ')
            else:
                with open(out + '.bin', 'wb') as w:
                    w.write(raw)
            print('EXTRACTED', key, 'type', dt, 'bytes', len(raw), '->', out)