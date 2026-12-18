#!/usr/bin/env python3
"""Self-probe for FreshRoot (M1-M4). No real client, no PC.
Implements the same wire facts as the server: 13B C2S / 16B S2C headers,
checksum table built from 0x4DB89129 (NOT standard CRC-32), 7001 11B envelope,
AES-ECB + zlib protection. Prints PASS/FAIL per item, never lies.
Usage: probe_freshroot.py <test-root> <exe-path>
"""
import json, os, shutil, socket, struct, subprocess, sys, time, zlib
from pathlib import Path

ROOT = Path(sys.argv[1]); EXE = sys.argv[2]
RESULTS = []
def check(name, ok, detail=""):
    RESULTS.append((name, bool(ok), detail))
    print(("PASS " if ok else "FAIL ") + name + (" | " + str(detail) if detail else ""), flush=True)

# --- byte references from ~/workspace/probe/s100-packets.log (S100 live capture) ---
# roster op2: request=33, 1 char "test" Lv1 job 0, 261B (was 186B with 3
# equipment rows; now 6 rows x 25B = +75B). The probe character is job 0
# (Swordman): the op5 body carries job=0 right after the name; the
# trailing U32 (=5) is the advancement pick, not the roster job.
ROSTER261 = bytes.fromhex("0201052000200001000000000001000000040000007465737400000000010000060c7e9b050600000000000000000000000000000000000000000ea028000000000000000000000000000000000000000000000f4038000000000000000000000000000000000000000000001070300000000000000000000000000000000000000000000011e0470000000000000000000000000000000000000000000012104000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000040000000000000000000000000000000000000000000000000000010000000001000000000000000000")
# --- starter equipment (per job, PVF Character/<Job>/<Job>.chr) ---
# (equipSlot, itemId, actorSlot) for the 6 starter pieces, equip-slot order.
# Probe character is job 0 (Swordman, greatsword 101030782); armor is the
# universal 残破的牛皮 set. actorSlot is the CLIENT's worn-slot numbering
# (2026-11-27: shoulder 15, waist 18, shoes 17 -- NOT the S100 decompile's
# 13/15/18; the decompile's values put the shoulder in the title spot).
# Weapon 12 / coat 14 / pants 16 are unchanged (proven by the S100 log).
PROBE_EQUIP6 = [(11, 101030782, 12), (12, 14400, 15), (13, 10400, 14),
                (14, 16400, 18), (15, 12400, 16), (16, 18400, 17)]
# Mode1 row durability per actorSlot (S100 log template: weapon 45,
# jacket 33, pants 27; new armor rows clone the jacket's 33).
PROBE_MODE1_DUR = {12: 45, 15: 33, 14: 33, 18: 33, 16: 27, 17: 33}
def check_mode1(body, template, char_id, label, exp=None, skills=None):
    # Mode1 (decompile CharacterPackets.Mode1 -> EquipmentRows, full):
    # U8 count then one 115B row per equipped item (slot order). The
    # 6-row form is 894B; prefix [0..132] and trailing [479..] are the
    # log template's (Id patched at [26..27]).
    # Dynamic fields (2026-11-27, option C): exp [28..35] and the skill
    # table in the trailing section come from the character's stored
    # state (Packets.Mode1Dynamic), not the frozen template -- the S100
    # log's town 549 (174 Lv.2, exp 1000) vs dungeon 549 (174 Lv.1, exp
    # 0) differ because the character leveled 1->2 in between (fixed-
    # level rule on level-up), not a town/dungeon quirk. Pass exp (U64
    # total) and skills ([(id, level)] sorted by Id) to assert them;
    # omit either to fall back to the template byte-compare.
    if len(body) != 894 or body[133] != 6:
        return False, f"{label} len={len(body)} count={body[133] if len(body) > 133 else None}"
    if body[:26] != template[:26]:
        return False, f"{label} prefix mismatch"
    if exp is None:
        if body[28:133] != template[28:133]:
            return False, f"{label} prefix mismatch"
    else:
        if struct.unpack_from("<Q", body, 28)[0] != exp:
            return False, f"{label} exp={struct.unpack_from('<Q', body, 28)[0]} want={exp}"
        if body[36:133] != template[36:133]:
            return False, f"{label} stats mismatch"
    if int.from_bytes(body[26:28], "little") != char_id:
        return False, f"{label} id={int.from_bytes(body[26:28], 'little')} want={char_id}"
    for i, (eslot, item, aslot) in enumerate(PROBE_EQUIP6):
        off = 134 + i * 115
        row = body[off:off+115]
        if row[0] != aslot or int.from_bytes(row[1:5], "little") != item:
            return False, f"{label} row{i} slot={row[0]} id={int.from_bytes(row[1:5], 'little')}"
        if int.from_bytes(row[5:9], "little") != 999999998:
            return False, f"{label} row{i} quality"
        if int.from_bytes(row[10:12], "little") != PROBE_MODE1_DUR[aslot]:
            return False, f"{label} row{i} dur={int.from_bytes(row[10:12], 'little')}"
    # Trailing (6 rows end at 824): 26B pre-skill block, tree0 count +
    # 3B/skill, tree1 count 0, 21B zero tail.
    if skills is None:
        if body[134+6*115:] != template[479:]:
            return False, f"{label} trailing mismatch"
    else:
        trail = 134 + 6 * 115
        if body[trail:trail+26] != template[479:505]:
            return False, f"{label} trailing pre-skill mismatch"
        if body[trail+26] != len(skills):
            return False, f"{label} skill count={body[trail+26]} want={len(skills)}"
        for i, (sid, slv) in enumerate(skills):
            off = trail + 27 + i * 3
            got_id = int.from_bytes(body[off:off+2], "little")
            got_lv = body[off+2]
            if got_id != sid or got_lv != slv:
                return False, f"{label} skill{i} id={got_id} lv={got_lv} want={sid}:{slv}"
        t1 = trail + 27 + 3 * len(skills)
        if body[t1] != 0:
            return False, f"{label} tree1 count={body[t1]} want=0"
        if body[t1+1:] != template[528:549]:
            return False, f"{label} trailing tail mismatch"
    return True, f"{label} ok 894B 6 rows"
def check_op13_main(body, template, label, gold=None):
    # op13 type-0 main inventory is the plain S100 template (town 464B
    # count 3, dungeon 311B count 2), NO equipment rows -- the 6 equipped
    # rows used to be appended here (1382B count 9 / 1229B count 8),
    # which duplicated the starter gear into the backpack; the equipped
    # display lives in op2 only (2026-11-26 fix4).
    # Gold row (row0, count U32LE at offset 11..14) is DYNAMIC since the
    # gold/cera fix: it carries the character's stored gold, not the
    # template's frozen S100 value (51 town / 0 dungeon). Mask it out of
    # the byte comparison; when `gold` is given, assert it separately.
    if len(body) != len(template) or int.from_bytes(body[3:5], "little") != int.from_bytes(template[3:5], "little"):
        return False, f"{label} len={len(body)} want={len(template)} count={int.from_bytes(body[3:5], 'little') if len(body) >= 5 else None} want={int.from_bytes(template[3:5], 'little')}"
    exp = bytearray(template)
    got = bytearray(body)
    exp[11:15] = b"\x00\x00\x00\x00"
    got[11:15] = b"\x00\x00\x00\x00"
    if bytes(got) != bytes(exp):
        return False, f"{label} base rows changed"
    if gold is not None:
        got_gold = struct.unpack_from("<I", body, 11)[0]
        if got_gold != gold:
            return False, f"{label} gold={got_gold} want={gold}"
    return True, f"{label} ok {len(template)}B count={int.from_bytes(template[3:5], 'little')} gold={struct.unpack_from('<I', body, 11)[0] if gold is None else gold}"
# op19 SKILLINFO: request=79, 73B protobuf, skills 5/1 46/1 169/1 190/1 174/1 179/7 511/1
SKILL19_73 = bytes.fromhex("4500000008131241080010001A060800100518011A060801102E18011A07080210A90118011A07080610BE0118011A07086610AE0118011A07086710B30118071A07086810FF031801")
# Town op19 for the probe's Lv.1 character is IDENTICAL to the dungeon
# one (174 Lv.1, SP 0). It used to patch [54] to 0x02 (174 Lv.2 in
# town) -- that reading was WRONG: the S100 log's town op19 (req 121,
# 174 Lv.2, SP 30) vs dungeon op19 (req 55-100, 174 Lv.1, SP 0) differ
# because the character LEVELED 1->2 in between and the fixed-level rule
# raised 174 on level-up (NO buy-skill request between req 100 and 121);
# the decompile has ONE Skills builder (ScenePackets.Skills, real levels,
# real SP) with no town/dungeon branch. A Lv.1 character's town op19 says
# 174 Lv.1, matching its stored state (see Packets.SkillInfoTown).
SKILL19_73_TOWN = SKILL19_73
# Expected skills of the probe's fresh character, sorted by Id (stored
# state: 174 Lv.1 -- the S100 template's Lv.2 is that character's state
# at capture, after its level-up).
PROBE_SKILLS = [(5, 1), (46, 1), (169, 1), (174, 1), (179, 7), (190, 1), (511, 1)]
# op28 DUNGEON_INFO: request=45, dungeon 7115, 38B
OP28_38 = bytes.fromhex("CB1B0000000000000300FFFF000000000C000000FFFFFFFF0000000000000000000000000000")
# op29 START_MAP: request=45, map 53127 room (0,0), seed FAADFD1F, 89B
OP29_53127 = bytes.fromhex("0000001FFDADFA0200010000000187CF0000030000000000009201F9F5000001000000FF00000000000000010000009301F9F5000001000000FF00000000000000020000009401F9F5000001000000FF0000000000000000FF")
# op37 EXP: request=62-64, 91B, U64 totalExp at [1..8] = 46/92/138
def exp_ref(total_exp):
    b = bytearray(91); b[0] = 1; struct.pack_into("<Q", b, 1, total_exp); return bytes(b)
# S100 LOGIN reply (request=0), 54B: peer identity, 127.0.0.1, port 20181.
def login54_ref(peer):
    b = bytearray(54)
    b[0:5] = bytes([1, 1, 1, 22, 1])
    struct.pack_into("<I", b, 5, peer)
    struct.pack_into("<I", b, 9, 9)
    b[13:22] = b"127.0.0.1"
    struct.pack_into("<I", b, 22, 20181)
    b[32] = 1; b[33] = 1
    return bytes(b)
# Full S100 log index (request -> S2C bodies), so the probe compares the
# town/quest bytes against the log itself instead of a second hand copy.
INDEX_PATH = Path(__file__).resolve().parent.parent / "s100_index.json"
S100IDX = json.loads(INDEX_PATH.read_text(encoding="utf-8")) if INDEX_PATH.exists() else []
def log_body(req, op, nth=0, cls=0):
    ms = [e for e in S100IDX if e.get("request") == req and e["dir"] == "S2C" and e["op"] == op and e["cls"] == cls]
    return bytes.fromhex(ms[nth]["hex"])
# C2S op36 town-entry body (log request=121, 21B): town 38, x 1677, y 222, dir 5.
OP36_BODY = bytes.fromhex("26000000008D06DE00052600000001000000000000")
# Quest accept replies (log request=127, quest 3145).
QUEST_ACK31 = bytes.fromhex("01490C0100000000")
QUEST_NOTI561 = bytes.fromhex("01000000490C01000000")
# op21 after accepting 3145: fields 2/3 are the CHARACTER LEVEL (S100
# decompile QuestPackets.Available + S100 log select case), NOT the quest
# count. The probe character is Lv.1 here, so fields are 1 -- the old
# value (fields=2) was copied from the S100 log where the character was
# already Lv.2 at the accept.
QUEST_OP21 = bytes.fromhex("0C00000008151001180120C918209E4C")
QUEST_SNAP342 = bytes.fromhex("789CEDC1310100000C02202359CEFE2BB113E80200000000000000000000000000000000000000000000000000000000902F0703B700A6")

# --- checksum table: same construction as the server ---
def build_table():
    table = [0]*256; num = 1
    step = 128
    while step != 0:
        num = (0x4DB89129 ^ (num >> 1)) if (num & 1) else (num >> 1)
        for i in range(0, 256, step << 1):
            for j in range(step):
                table[i+step+j] = table[i+j] ^ num
        step >>= 1
    return table
TABLE = build_table()
def checksum(data):
    acc = 0xFFFFFFFF
    for b in data:
        acc = TABLE[(acc ^ b) & 0xFF] ^ (acc >> 8)
    return (~acc) & 0xFFFFFFFF

def encode_client(cls, op, seq, body):
    frame = bytearray(13 + len(body))
    frame[0] = cls
    struct.pack_into("<H", frame, 1, op)
    struct.pack_into("<I", frame, 3, len(frame))
    struct.pack_into("<H", frame, 11, seq)
    frame[13:] = body
    struct.pack_into("<I", frame, 7, checksum(bytes(frame[11:])))
    return bytes(frame)

def read_exact(sock, n):
    buf = b""
    while len(buf) < n:
        chunk = sock.recv(n - len(buf))
        if not chunk: raise EOFError("connection closed")
        buf += chunk
    return buf

def read_server_frame(sock):
    head = read_exact(sock, 16)
    total = struct.unpack_from("<I", head, 3)[0]
    rest = read_exact(sock, total - 16) if total > 16 else b""
    frame = head + rest
    cls, op = frame[0], struct.unpack_from("<H", frame, 1)[0]
    compressed = frame[15] == 1
    if not compressed:
        if checksum(frame[11:]) != struct.unpack_from("<I", frame, 7)[0]:
            raise ValueError(f"bad server checksum op={op}")
    body = bytearray(frame[16:])
    # Class-0 op1 bodies are ChannelInfo-obfuscated on the wire (XOR 0xB5,
    # rotate-left 2); deobfuscate to the plaintext the log records.
    if cls == 0 and op == 1:
        for i in range(len(body)):
            v = body[i]
            body[i] = (((v << 6) | (v >> 2)) & 0xFF) ^ 0xB5
    return cls, op, bytes(body)

def read_channel_frame(sock):
    head = read_exact(sock, 11)
    total = struct.unpack_from("<I", head, 2)[0]
    body = read_exact(sock, total - 11) if total > 11 else b""
    return head[0], head[1], body

def aes_ecb_decrypt(data, key):
    # openssl CLI (no extra python dependency on this VM)
    k = key.encode("ascii").ljust(16, b"\0")[:16].hex()
    p = subprocess.run(["openssl", "enc", "-aes-128-ecb", "-d", "-K", k, "-nopad"],
                       input=data, capture_output=True, timeout=30)
    if p.returncode != 0:
        raise RuntimeError("openssl aes decrypt failed: " + p.stderr.decode(errors="replace")[:200])
    return p.stdout

def unprotect(blob, key):
    raw = zlib.decompress(blob)
    dec = aes_ecb_decrypt(raw, key)
    return dec

def login_body(mid):
    # Real S4 C2S LOGIN: [u32 len][Mid] + 1 unknown byte + [u32 len][signature]
    # + website byte + [u32 len][numeric blob] + [u32 len][TenBount 512B]
    # + u32 versionFront + u32 versionBack + u32 packedVersion + u16 group.
    # No password. Admission is by Mid only.
    b = bytearray()
    m = mid.encode()
    b += struct.pack("<I", len(m)) + m
    b += b"\x00"
    b += struct.pack("<I", 0)
    b += b"\x00"
    b += struct.pack("<I", 0)
    b += struct.pack("<I", 512) + bytes(512)
    b += struct.pack("<IIIH", 0, 0, 0, 0)
    return bytes(b)

def put_str(b, s):
    e = s.encode()
    return struct.pack("<H", len(e)) + e

class GameConn:
    def __init__(self):
        self.s = socket.create_connection(("127.0.0.1", CFG["gamePort"]), timeout=10)
        self.seq = 0
        # The server sends S2C op1 (54B) FIRST, immediately on TCP connect
        # (S100 log: first game packet is S2C op1 request=0; there is no C2S
        # LOGIN in the log). Read and verify it here, before sending anything.
        cls, op, body = read_server_frame(self.s)
        check("M1.game-connect-op1", cls == 1 and op == 1 and len(body) == 54,
              f"got cls={cls} op={op} body={len(body)}")
    def send(self, op, body=b"", cls=1):
        self.s.sendall(encode_client(cls, op, self.seq, body)); self.seq += 1
    def recv(self):
        return read_server_frame(self.s)
    def expect(self, name, want_op, want_cls=0):
        cls, op, body = self.recv()
        ok = (op == want_op and cls == want_cls)
        check(name, ok, f"got cls={cls} op={op} body={len(body)}")
        return body if ok else None
    def drain_burst(self, name):
        # Roster burst sent after every op2 (S100 log request=5/33): op108
        # (27B compressed), op1588 (9B), op1631 (12B), op1363 (5B), op1767 (4B).
        # op1363 is the 5B empty form only when no adventure-group name is set;
        # once a name is set (op684) it is the named form (see drain_burst_named).
        want = [(108, 27), (1588, 9), (1631, 12), (1363, 5), (1767, 4)]
        got = []
        for want_op, want_len in want:
            cls, op, body = self.recv()
            got.append((op, len(body)))
        ok = got == want
        check(name, ok, f"got={got}")
    def drain_burst_named(self, name, adv_name):
        # Roster burst when an adventure-group name is set: op1363 is the
        # named form [u32 len][GBK name][01] instead of the 5B empty form.
        nb = adv_name.encode("gbk")
        want1363 = struct.pack("<I", len(nb)) + nb + b"\x01"
        got = []
        ok1363 = False
        for want_op in (108, 1588, 1631, 1363, 1767):
            cls, op, body = self.recv()
            got.append((op, len(body)))
            if op == 1363:
                ok1363 = (body == want1363)
        ok = [x[0] for x in got] == [108, 1588, 1631, 1363, 1767] and ok1363
        check(name, ok, f"got={got} op1363_named={ok1363}")
    def drain_select_burst(self, name, char_id, op561=bytes(4)):
        # Select burst, byte-for-byte the S100 log request=35 (S2C seq 26-54),
        # sent after the 246B op4 ACK. op2-637 embeds the account, so only
        # length + char name are asserted for it; op2-204 is account-free.
        # op561 is the ACTIVE (accepted) quest list, so its bytes depend
        # on the character: a fresh character has none (4B zeros, the
        # S100 log's select); a character holding 3145 sends the 10B
        # QUEST_NOTI561. Pass the right one per call site.
        exp = [
            (0, 376, log_body(35, 376)), (0, 440, log_body(35, 440)),
            (0, 402, log_body(35, 402)), (0, 426, log_body(35, 426)),
            (0, 397, log_body(35, 397)), (0, 1372, log_body(35, 1372)),
            (0, 715, b"\x00"), (0, 2086, bytes(4)),
            (1, 897, log_body(35, 897, cls=1)), (0, 1370, log_body(35, 1370)),
            (0, 99, bytes([0, 0])), (1, 15, bytes([1, 1, 0])),
            (0, 36, log_body(35, 36)),
            (0, 344, log_body(35, 344, 0)), (0, 344, log_body(35, 344, 1)),
            (0, 344, log_body(35, 344, 2)), (0, 344, log_body(35, 344, 3)),
            (0, 344, log_body(35, 344, 4)), (0, 1585, log_body(35, 1585)),
            (0, 362, log_body(35, 362)), (0, 1, log_body(35, 1)),
            (0, 105, b"\x00"), (0, 2, "len637"), (0, 2, "op2-204"),
            (0, 345, bytes(20)), (0, 561, op561),
            (0, 342, QUEST_SNAP342), (0, 21, log_body(35, 21)),
            (0, 124, struct.pack("<I", char_id)), (0, 118, log_body(35, 118)),
        ]
        got_ops = []
        ok = True
        bad = []
        for i, (wcls, wop, want) in enumerate(exp):
            cls, op, body = self.recv()
            got_ops.append(op)
            if cls != wcls or op != wop:
                ok = False; bad.append(f"#{i} want cls={wcls} op={wop} got cls={cls} op={op}"); continue
            if want == "len637":
                if not (len(body) == 637 and body[151:155] == b"test"):
                    ok = False; bad.append(f"#{i} op2-637 len={len(body)} name={body[151:155] if len(body) > 155 else b''}")
            elif want == "op2-204":
                # op2 204B: [26] and [140] are the character Id (S100: 01
                # for Id=1, 08 for Id=8); the rest is the log template.
                ref = bytearray(log_body(35, 2, 1))
                ref[26] = char_id & 0xFF; ref[140] = char_id & 0xFF
                if body != bytes(ref):
                    ok = False; bad.append(f"#{i} op=2 len={len(body)} want=204 id={char_id}")
            elif body != want:
                ok = False; bad.append(f"#{i} op={op} len={len(body)} want={len(want)}")
        check(name, ok, f"ops={got_ops} bad={bad[:4]}")
    def drain_dungeon_entry(self, name, char_id):
        # Dungeon-entry burst, byte-for-byte the S100 log request=45 (S2C seq
        # 62-95), sent in reply to C2S op16. op9 comes BEFORE the op16 ACK.
        # op2-637 embeds the account (len + name only); op2-549 is
        # account-free, so it is byte-compared. Returns (op28_body, op29_body).
        # op2-549 and op86 embed the character Id ([26..27] / [1]), so the
        # expected bodies are patched to this connection's char_id before
        # comparing (the S100 log reference is Id=1; M4's g2 has Id=2).
        # op2-549 is checked structurally (check_mode1, 6-row 894B form)
        # and the op13 main structurally (check_op13_main, 1229B), not
        # byte-compared to the 3-row / no-equipment log templates.
        exp86 = bytearray(log_body(45, 86))
        exp86[1] = char_id & 0xFF
        exp = [
            (0, 9, log_body(45, 9)),
            (1, 16, bytes([1, 3]) + struct.pack("<H", char_id)),
            (0, 5, log_body(45, 5)), (0, 105, b"\x00"), (0, 2, "len637"),
            (0, 13, log_body(45, 13, 0)), (0, 1437, log_body(45, 1437)),
            (0, 13, log_body(45, 13, 1)), (0, 2, "mode1"),
            (0, 13, "op13main"), (0, 13, log_body(45, 13, 3)),
            (0, 13, log_body(45, 13, 4)), (0, 13, log_body(45, 13, 5)),
            (0, 13, log_body(45, 13, 6)), (0, 13, log_body(45, 13, 7)),
            (0, 205, log_body(45, 205)),
            (0, 537, log_body(45, 537, 0)), (0, 537, log_body(45, 537, 1)),
            (0, 537, log_body(45, 537, 2)), (0, 537, log_body(45, 537, 3)),
            (0, 1947, log_body(45, 1947)),
            (0, 14, log_body(45, 14, 0)), (0, 14, log_body(45, 14, 1)),
            (0, 1617, log_body(45, 1617)), (0, 86, bytes(exp86)),
            (0, 251, log_body(45, 251)),
            (0, 1546, log_body(45, 1546, 0)), (0, 1546, log_body(45, 1546, 1)),
            (0, 1546, log_body(45, 1546, 2)), (0, 1546, log_body(45, 1546, 3)),
            (0, 28, OP28_38), (0, 29, "startmap"),
            (0, 36, log_body(45, 36)), (0, 120, log_body(45, 120)),
        ]
        got_ops = []
        ok = True
        bad = []
        body28 = None
        body29 = None
        for i, (wcls, wop, want) in enumerate(exp):
            cls, op, body = self.recv()
            got_ops.append(op)
            if cls != wcls or op != wop:
                ok = False; bad.append(f"#{i} want cls={wcls} op={wop} got cls={cls} op={op}"); continue
            if want == "len637":
                if not (len(body) == 637 and body[151:155] == b"test"):
                    ok = False; bad.append(f"#{i} op2-637 len={len(body)} name={body[151:155] if len(body) > 155 else b''}")
            elif want == "mode1":
                ok549, msg549 = check_mode1(body, log_body(45, 2, 1), char_id, "op2-549", exp=0, skills=PROBE_SKILLS)
                if not ok549:
                    ok = False; bad.append(f"#{i} {msg549}")
            elif want == "op13main":
                ok13, msg13 = check_op13_main(body, log_body(45, 13, 2), "op13-main", gold=0)
                if not ok13:
                    ok = False; bad.append(f"#{i} {msg13}")
            elif want == "startmap":
                ref29 = bytearray(OP29_53127); ref29[3:7] = struct.pack("<I", 0x1F2E3D4C)
                if body != bytes(ref29):
                    ok = False; bad.append(f"#{i} op29 mismatch len={len(body)}")
                body29 = body
            elif op == 28:
                body28 = body
                if body != want:
                    ok = False; bad.append(f"#{i} op28 mismatch len={len(body)}")
            elif body != want:
                ok = False; bad.append(f"#{i} op={op} len={len(body)} want={len(want)}")
        check(name, ok, f"ops={got_ops} bad={bad[:4]}")
        return body28, body29
    def drain_finish_loading(self, name):
        # Finish-loading burst, byte-for-byte the S100 log request=55 (S2C seq
        # 99-109), sent in reply to C2S op37. op30 is 5 zero bytes (not 4B
        # charId); op3 (4B `01 01 00 01`, class 0) comes after op36.
        exp = [
            (1, 37, b"\x01"), (0, 30, bytes(5)), (0, 19, SKILL19_73),
            (0, 1361, log_body(55, 1361)), (0, 120, log_body(55, 120)),
            (0, 36, log_body(55, 36)), (0, 3, log_body(55, 3)),
            (0, 172, log_body(55, 172)), (0, 174, log_body(55, 174)),
            (0, 528, log_body(55, 528)), (0, 473, log_body(55, 473)),
        ]
        got_ops = []
        ok = True
        bad = []
        for i, (wcls, wop, want) in enumerate(exp):
            cls, op, body = self.recv()
            got_ops.append(op)
            if cls != wcls or op != wop:
                ok = False; bad.append(f"#{i} want cls={wcls} op={wop} got cls={cls} op={op}"); continue
            if body != want:
                ok = False; bad.append(f"#{i} op={op} len={len(body)} want={len(want)}")
        check(name, ok, f"ops={got_ops} bad={bad[:4]}")
    def close(self):
        self.s.close()

CFG = None
def main():
    global CFG
    if not S100IDX:
        raise SystemExit("Full reference probe requires s100_index.json. Run tools/probe_creation.py for the self-contained creation regression.")
    ROOT.mkdir(parents=True, exist_ok=True)
    # Channel fixture: Serve100's OWN table (repo root channel_info_s100.etc),
    # 21 groups / 367 rows; the server filters + ports it to S100's real msg 18
    # (21 groups / 187 channels). The S4 client's own table (channel_info_s4.etc)
    # stays in the repo as reference only and is NOT used here.
    shutil.copy(Path(__file__).resolve().parent.parent / "channel_info_s100.etc",
                ROOT / "channel_info.etc")
    CFG = {"publicAddress": "127.0.0.1", "channelPort": 17101, "gamePort": 10119,
           "gmPort": 18081, "channelScriptPath": "channel_info.etc",
           "database": {"host": "127.0.0.1", "port": 5432, "database": "serve100",
                        "username": "serve100", "password": "arad100test"},
           "maxCharactersPerAccount": 32, "logPath": "log/server.log"}
    (ROOT / "config.json").write_text(json.dumps(CFG, indent=2))
    DOTNET = os.environ.get("DOTNET_EXE") or shutil.which("dotnet") or os.path.expanduser("~/.dotnet-sdk10/dotnet")
    exe = EXE  # path to FreshRoot.dll; run through the SDK dotnet (no global runtime)
    def run_cli(*a):
        r = subprocess.run([DOTNET, exe, *a, "--root", str(ROOT)], capture_output=True, text=True, timeout=60)
        return r
    r = run_cli("create-account", "testuser", "testpass123")
    check("M1.cli-create-account", r.returncode == 0, r.stdout.strip().splitlines()[-1] if r.stdout else r.stderr[:200])
    r = run_cli("create-account", "testuser2", "testpass123")
    check("M1.cli-create-account2", r.returncode == 0)
    proc = subprocess.Popen([DOTNET, exe, "run", "--root", str(ROOT)],
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    try:
        ready = ROOT / "state" / "ready"
        for _ in range(60):
            if ready.exists(): break
            time.sleep(0.5)
        check("M1.server-ready", ready.exists())
        if not ready.exists():
            print("server did not become ready"); return 1
        # ---------- M1: 7001 ----------
        cs = socket.create_connection(("127.0.0.1", CFG["channelPort"]), timeout=10)
        def ch_send(t, body=b""):
            f = bytearray(11 + len(body)); f[0] = 0; f[1] = t
            struct.pack_into("<I", f, 2, len(f)); f[10] = 1; f[11:] = body
            cs.sendall(bytes(f))
        ch_send(11)
        _, t, body = read_channel_frame(cs)
        # S100 Key reply: 36 bytes, 4 zero bytes + 14-byte key at offset 4.
        key = body[4:18].decode("ascii", "replace")
        import re
        check("M1.7001-key", t == 12 and len(body) == 36 and body[:4] == b"\0" * 4
              and re.fullmatch(r"\d{8}000006", key) is not None, f"type={t} len={len(body)} key={key}")
        ch_send(9)
        _, t, body = read_channel_frame(cs)
        script_plain = unprotect(body, key)
        # Strongest check: the Script plaintext must reproduce S100's real
        # msg 10 plaintext byte-for-byte (GBK, 30756 bytes incl. trailing
        # zero). The decrypted blob is zero-padded to a multiple of 16.
        op10_ref = Path(__file__).resolve().parent.parent / "s100_op10_plain.bin"
        if not op10_ref.exists():
            op10_ref = Path("/tmp/s100_op10_plain.bin")
        if op10_ref.exists():
            want10 = op10_ref.read_bytes()
            check("M1.7001-script-op10-bytes", t == 10 and script_plain[:len(want10)] == want10,
                  f"type={t} got_len={len(script_plain)} want_len={len(want10)}")
        else:
            check("M1.7001-script-op10-bytes", False, "reference s100_op10_plain.bin not found")
        ch_send(17, bytes(24))
        # S100 sends ONLY op18 in reply to op17 (no second op10; the
        # "second op10" in the S100 log is just the client-side record of
        # the SAME op10 sent in reply to op9). After op18 the server
        # CLOSES the channel (its stage machine returns when stage==3);
        # that close is the client's signal to move to the game port.
        # This client skips op9 (Script cached), so FreshRoot closes the
        # channel after op18 regardless of whether op9 happened.
        _, t, body = read_channel_frame(cs)
        plain = unprotect(body, key)
        # The server should have closed the channel after op18: a further
        # read must hit EOF (b""), not another frame.
        try:
            more = cs.recv(11, socket.MSG_WAITALL)
        except OSError:
            more = b""
        check("M1.7001-op17-close-after-op18", more == b"", f"extra_bytes={len(more)}")
        # strip zero padding: parse from the front
        off = 0
        def u32():
            nonlocal off
            v = struct.unpack_from("<I", plain, off)[0]; off += 4; return v
        groups = u32(); ok = (t == 18 and groups == 21)
        total_ch = 0; ports = []; gids = []; entries = {}
        for _ in range(groups):
            gid = u32(); gids.append(gid); n = u32(); total_ch += n
            for _ in range(n):
                name = plain[off:off+20].rstrip(b"\0").decode(); off += 20
                cap = u32(); online = u32()
                ip = plain[off:off+32].rstrip(b"\0").decode(); off += 32
                port = u32(); ports.append(port)
                entries[(gid, int(name.replace("#ch.", "")))] = port
                ok = ok and cap == 500 and ip == "127.0.0.1"
        wire_order = [1, 2, 3, 4, 5, 6, 7, 8, 9, 99, 100, 101, 111, 103, 104, 105, 106, 107, 108, 110, 102]
        check("M1.7001-directory", ok and total_ch == 187 and len(set(ports)) == 187
              and ports and ports[0] == 10019 and gids == wire_order
              and entries.get((111, 1)) == 20207,
              f"type={t} groups={groups} gids={gids} channels={total_ch} uniq_ports={len(set(ports))} first_port={ports[0] if ports else None} port111={entries.get((111, 1))}")
        # 64-byte entries: 4 + 21 groups * 8 + 187 channels * 64 = 12140
        # meaningful bytes; the rest of the decrypted blob is zero padding.
        check("M1.7001-directory-64b", off == 12140 and all(b == 0 for b in plain[off:]),
              f"consumed={off} plain_len={len(plain)}")
        # Strongest check: the Directory plaintext must reproduce S100's real
        # msg 18 plaintext byte-for-byte (online=0 in the reference capture).
        # Reference lives in the repo (s100_msg18_plain.bin); /tmp is fallback
        # only because /tmp gets cleaned.
        ref = Path(__file__).resolve().parent.parent / "s100_msg18_plain.bin"
        if not ref.exists():
            ref = Path("/tmp/s100_msg18_plain.bin")
        if ref.exists():
            want = ref.read_bytes()
            check("M1.7001-directory-msg18-bytes", plain[:len(want)] == want,
                  f"got_len={len(plain)} want_len={len(want)} ref={ref}")
        else:
            check("M1.7001-directory-msg18-bytes", False, "reference s100_msg18_plain.bin not found")
        cs.close()
        # ---------- M1: game ----------
        # S100 sends NOTHING on TCP connect; the 54B LOGIN reply comes only
        # after C2S LOGIN (log request=0). First connection = peer 1.
        g = GameConn()
        g.send(1, login_body("testuser"))
        cls, op, body = g.recv()
        check("M1.login54", cls == 1 and op == 1 and body == login54_ref(1),
              f"cls={cls} op={op} body={len(body)} equal={body == login54_ref(1)}")
        # op684 adventure group (冒险团): C2S [u32 len][GBK name], S2C 01 (S100 log req=32).
        g.send(684, struct.pack("<I", 4) + b"test")
        cls, op, body = g.recv()
        check("M1.adventure-group684", cls == 1 and op == 684 and body == bytes([1]),
              f"cls={cls} op={op} body={body.hex() if body else ''}")
        # op1436 check adventure-group name: C2S [u32 len][name], S2C 01 + [u32 len][name] (S100 log req=18).
        g.send(1436, struct.pack("<I", 6) + b"123456")
        cls, op, body = g.recv()
        check("M1.check-name1436", cls == 1 and op == 1436 and body == bytes([1]) + struct.pack("<I", 6) + b"123456",
              f"cls={cls} op={op} body={body.hex() if body else ''}")
        # op1430 check name (same shape as op1436, S100 log req=19).
        g.send(1430, struct.pack("<I", 6) + b"123456")
        cls, op, body = g.recv()
        check("M1.check-name1430", cls == 1 and op == 1430 and body == bytes([1]) + struct.pack("<I", 6) + b"123456",
              f"cls={cls} op={op} body={body.hex() if body else ''}")
        # op1715 heartbeat echo: S2C = 01 + body[13..16] + 00 (S100 log req=12/17).
        hb = bytearray(17); hb[13] = 0x79; hb[14] = 0xFF; hb[15] = 0x4E
        g.send(1715, bytes(hb))
        cls, op, body = g.recv()
        check("M1.heartbeat1715", cls == 1 and op == 1715 and body == bytes([1, 0x79, 0xFF, 0x4E, 0]),
              f"cls={cls} op={op} body={body.hex() if body else ''}")
        g.send(8)
        body = g.expect("M1.roster-empty", 2)
        g.drain_burst_named("M1.roster-empty-burst", "test")
        # new roster layout: [0]=2, [1]=count, header 15B + trailer 10B = 25B when empty
        check("M1.roster-empty-count0", len(body) == 25 and body[1] == 0, f"len={len(body)} count={body[1] if body else -1}")
        # create (name "test" so the roster is byte-comparable with the S100 log)
        # real C2S op5 (S100 log req=33, 21B): [U8 slot][U32 nameLen][GBK name]
        # [U32 0][U16 0][U8 0xFF][U8 0][U32 job]; job=5 matches S100 "test".
        g.send(5, bytes([0]) + struct.pack("<I", 4) + b"test" + struct.pack("<I", 0) + struct.pack("<H", 0) + bytes([0xFF, 0]) + struct.pack("<I", 5))
        b = g.expect("M1.create-ack", 5, want_cls=1)
        check("M1.create-ack-body", b == bytes([1]) + struct.pack("<H", 1) + struct.pack("<I", 4) + b"test",
              f"body={b.hex() if b else ''}")
        char_id = struct.unpack_from("<H", b, 1)[0] if b else 0
        body = g.expect("M1.roster-after-create", 2)
        g.drain_burst_named("M1.roster-after-create-burst", "test")
        check("M1.roster-count1", body == ROSTER261, f"len={len(body)} want=261 equal={body == ROSTER261}")
        g.send(8)
        body = g.expect("M1.roster-list-again", 2)
        g.drain_burst_named("M1.roster-list-again-burst", "test")
        # new layout parse: header 15B, then per char U16 idx + Str(U32 len + name)
        nm = body[21:21+struct.unpack_from("<I", body, 17)[0]].decode() if len(body) > 21 else ""
        check("M1.roster-fields", body == ROSTER261 and nm == "test", f"name={nm}")
        # op1363 named form: once an adventure-group name is set (op684), the
        # roster burst's op1363 must carry the name; the empty 5B form made
        # the client pop the naming dialog again after creation (user 2026-11-25).
        g.send(684, struct.pack("<I", 7) + b"advtest")
        g.expect("M1.adventure-group684", 684, want_cls=1)
        g.send(8)
        body = g.expect("M1.roster-after-advgroup", 2)
        g.drain_burst_named("M1.roster-burst1363-named", "advtest")
        # op143 CHANGE_TUTORIAL_FLAG: C2S 6B -> S2C class-1 2B `01 00`.
        g.send(143, bytes(6))
        cls, op, body = g.recv()
        check("M1.tutorial-flag143", cls == 1 and op == 143 and body == bytes([1, 0]),
              f"cls={cls} op={op} body={body.hex() if body else ''}")
        g.send(4, struct.pack("<H", 0))
        b = g.expect("M1.select-ack", 4, want_cls=1)
        # op4 ACK is the 246B log body ([227]=0 tutorial character, [231]=38),
        # not the old 15B short ACK (which made the client read [227] out of
        # bounds and flash-crash, user 2026-11-25 10:06).
        check("M1.select-ack-246", b is not None and len(b) == 246 and b[227] == 0 and b[231] == 38,
              f"len={len(b) if b else 0} [227]={b[227] if b and len(b) > 227 else '?'}")
        g.drain_select_burst("M1.select-burst-35", char_id)
        # op63 (S100 log request=37, after select): C2S 0B -> S2C class-1 op63
        # 1B `01` + class-0 op53 13B. Leaving it unanswered made the client
        # disconnect after the select burst (user: 网络连接中断(-1)).
        g.send(63)
        cls, op, body = g.recv()
        ok63 = (cls == 1 and op == 63 and body == bytes([1]))
        cls, op, body53 = g.recv()
        ok53 = (cls == 0 and op == 53 and body53 == bytes.fromhex("01000000000000000000000000"))
        check("M1.op63-reply", ok63 and ok53, f"op63={ok63} op53={ok53} len53={len(body53) if body53 else 0}")
        # op35 (S100 log request=42): C2S 7B [U16 x][U16 y][U8 dir][U16 104],
        # NO reply. The old handler read [I32 x][I32 y] (8B) -> the second
        # ReadI32 threw ArgumentOutOfRange, uncaught, killing the session
        # silently; the client then lost op15 and failed op197 with
        # WSAECONNABORTED (network interrupted). Verify the session survives
        # op35 by sending op120 right after and expecting its 3B ack.
        g.send(35, bytes.fromhex("c201ea00056800"))
        g.send(120)
        cls, op, body = g.recv()
        check("M1.op35-no-crash", cls == 1 and op == 120 and body == bytes([1, 0, 0]),
              f"cls={cls} op={op} body={body.hex() if body else None}")
        # ---------- M2: town entry (S100 request=121, triggered by C2S op36) ----------
        # C2S op120 is NOT a town trigger: S100 replies class-1 op120 01 00 00.
        g.send(120, b"")
        cls, op, body = g.recv()
        check("M2.blacklist-ack120", cls == 1 and op == 120 and body == bytes([1, 0, 0]),
              f"cls={cls} op={op} body={body.hex() if body else ''}")
        g.send(36, OP36_BODY)
        # Expected sequence: the 36 S2C packets of log request=121 in order.
        # No trailing op1367: S100 has 0 occurrences (removed 2026-11-25).
        # op19 here sends the stored levels (174 Lv.1 for the Lv.1 probe
        # char); the S100 town Lv.2 was a level-up effect, not a town marker.
        exp_seq = [
            (0, 23, log_body(121, 23)), (0, 24, log_body(121, 24)),
            (0, 9, log_body(121, 9)), (0, 105, log_body(121, 105)),
            (0, 2, "len637"), (0, 13, log_body(121, 13, 0)),
            (0, 1437, log_body(121, 1437)), (0, 13, log_body(121, 13, 1)),
            (0, 2, "len549"), (0, 13, "op13main"),
            (0, 13, log_body(121, 13, 3)), (0, 13, log_body(121, 13, 4)),
            (0, 13, log_body(121, 13, 5)), (0, 13, log_body(121, 13, 6)),
            (0, 13, log_body(121, 13, 7)),
            # Warehouse containers (2026-11-25 21:16, NOT in S100's log):
            # op13 container 2 (personal, 6B empty, cap 8 = stage 0) and
            # container 12 (account, 9B empty, cap 0 = not created). The
            # chest opens both; without them the client crashes (and S100's
            # chest crashes too -- S100 never sends 2/12 in this flow).
            # Sent after c48 so the S100 op13 order (1,47,0,7,31,38,46,48)
            # is preserved.
            (0, 13, bytes([2, 8, 0, 0, 0, 0])),
            (0, 13, bytes([12, 0, 0, 0, 0, 0, 0, 0, 0])),
            (0, 205, log_body(121, 205)),
            (0, 537, log_body(121, 537, 0)), (0, 537, log_body(121, 537, 1)),
            (0, 537, log_body(121, 537, 2)), (0, 537, log_body(121, 537, 3)),
            (0, 1947, log_body(121, 1947)), (0, 14, log_body(121, 14, 0)),
            (0, 14, log_body(121, 14, 1)), (0, 1617, log_body(121, 1617)),
            (0, 86, log_body(121, 86)), (0, 251, log_body(121, 251)),
            (0, 1546, log_body(121, 1546, 0)), (0, 1546, log_body(121, 1546, 1)),
            (0, 1546, log_body(121, 1546, 2)), (0, 1546, log_body(121, 1546, 3)),
            (0, 19, SKILL19_73_TOWN), (0, 120, log_body(121, 120)),
            (0, 1361, log_body(121, 1361)), (0, 172, log_body(121, 172)),
            (0, 174, log_body(121, 174)), (0, 528, log_body(121, 528)),
            (0, 473, log_body(121, 473)),
            # WorldTree state (noti 2163, 238B, initial all-zero), sent
            # after op473 at the end of the town burst. S100 regression
            # test asserts the town sends native N2163 after publishing
            # the event catalog; FreshRoot never sent it and the client
            # faults opening the 9758 WorldTree entry-quest popup.
            (0, 2163, bytes(238)),
        ]
        got_ops = []
        town_ok = True
        town_bad = []
        for i, (wcls, wop, want) in enumerate(exp_seq):
            cls, op, body = g.recv()
            got_ops.append(op)
            if cls != wcls or op != wop:
                town_ok = False; town_bad.append(f"#{i} want cls={wcls} op={wop} got cls={cls} op={op}"); continue
            if want == "len637":
                # op2 637B embeds the logged session's account "123456"; our
                # probe account is testuser, so only length + char name are
                # asserted for this packet (see S100LogBytes comment).
                if not (len(body) == 637 and body[151:155] == b"test"):
                    town_ok = False; town_bad.append(f"#{i} op2-637 len={len(body)} name={body[151:155] if len(body) > 155 else b''}")
            elif want == "len549":
                ok549, msg549 = check_mode1(body, log_body(121, 2, 1), char_id, "op2-549", exp=0, skills=PROBE_SKILLS)
                if not ok549:
                    town_ok = False; town_bad.append(f"#{i} {msg549}")
            elif want == "op13main":
                ok13, msg13 = check_op13_main(body, log_body(121, 13, 2), "op13-main", gold=0)
                if not ok13:
                    town_ok = False; town_bad.append(f"#{i} {msg13}")
            elif body != want:
                town_ok = False; town_bad.append(f"#{i} op={op} len={len(body)} want={len(want)}")
        check("M2.town-seq-121-bytes", town_ok, f"ops={got_ops} bad={town_bad[:4]}")
        # op36 area round-trip (2026-11-25 Seria-room re-entry fix):
        # C2S op36 [4] is the target Area (S100 TownChange: b[4]).
        # FreshRoot used to skip [4], so s.Area stayed 0 and every op23
        # carried area=0 -- the client always loaded Elvenguard no matter
        # which door was used. Send op36 into the Seria room (area 1,
        # 450,234) and verify the first two burst packets carry area=1.
        # op23 CORRECT layout (S100 ScenePackets.Area):
        #   U16 Id [0..1], U32 town [2..5], U8 area [6], U16 x [7..8],
        #   U16 y [9..10], U8 dir [11], U8 area_state [12].
        # op24 CORRECT layout (S100 CharacterPackets.Town):
        #   U32 town [0..3], U8 area [4], U16 count [5..6], U16 Id [7..8],
        #   U16 x [9..10], U16 y [11..12], U8 dir [13], U8 state [14], U8 1 [15].
        # NOTE: op24 [4] used to be hardcoded 0 -- the client reads area
        # from op24 too, so op23=1 + op24=0 still loaded Elvenguard.
        # (S100 answers op36 with a minimal TownArrival of op23+op24
        # only, but FreshRoot keeps the full burst here: the probe's M2
        # flow enters town via op36 and needs the burst, and the op24
        # area fix is the proven bug. Revisit minimal arrival only if
        # the user still lands in Elvenguard after this fix.)
        # After op23+op24, drain the remaining 37 burst packets.
        op36_seria = bytes.fromhex("2600000001c201ea00052600000000000000000000")
        g.send(36, op36_seria)
        cls, op, body = g.recv()
        area_ok = (cls == 0 and op == 23 and len(body) == 13
                   and body[2:6] == struct.pack("<I", 38)
                   and body[6] == 1
                   and body[7:9] == struct.pack("<H", 450)
                   and body[9:11] == struct.pack("<H", 234))
        check("M2.op36-area1-op23", area_ok,
              f"cls={cls} op={op} len={len(body)} town={struct.unpack_from('<I', body, 2)[0] if len(body) >= 6 else None} area={body[6] if len(body) >= 7 else None} x={struct.unpack_from('<H', body, 7)[0] if len(body) >= 9 else None} y={struct.unpack_from('<H', body, 9)[0] if len(body) >= 11 else None}")
        cls, op, body = g.recv()
        area24_ok = (cls == 0 and op == 24 and len(body) == 16
                     and body[0:4] == struct.pack("<I", 38)
                     and body[4] == 1
                     and body[7:9] == struct.pack("<H", char_id)
                     and body[9:11] == struct.pack("<H", 450)
                     and body[11:13] == struct.pack("<H", 234))
        check("M2.op36-area1-op24", area24_ok,
              f"cls={cls} op={op} len={len(body)} town={struct.unpack_from('<I', body, 0)[0] if len(body) >= 4 else None} area={body[4] if len(body) >= 5 else None} x={struct.unpack_from('<H', body, 9)[0] if len(body) >= 11 else None} y={struct.unpack_from('<H', body, 11)[0] if len(body) >= 13 else None}")
        for _ in range(37):
            g.recv()
        # WorldTree state (noti 2163, 238B, initial all-zero) is the 40th
        # town-burst packet, sent after op473. EVIDENCE: S100 regression
        # test asserts the town sends native N2163 after publishing the
        # event catalog (WorldTreePackets.State = 18x13B slots + U32
        # points = 238B); FreshRoot never sent it, and the client faults
        # opening the 9758 WorldTree entry-quest popup with no WorldTree
        # state. Consume + verify it here so it does not leak into the
        # next test's packet stream.
        cls, op, body = g.recv()
        check("M2.town-worldtree2163", cls == 0 and op == 2163 and len(body) == 238 and body == bytes(238),
              f"cls={cls} op={op} len={len(body)}")
        g.send(485)
        cls, op, body = g.recv()
        check("M2.skill19-7-skills-179lv7", op == 19 and body == SKILL19_73_TOWN, f"op={op} len={len(body)} equal={body == SKILL19_73_TOWN}")
        # C2S op31 body is [u16 op][u16 questId] (log: 1F00490C), not U32.
        g.send(31, struct.pack("<HH", 31, 3145))
        got = [g.recv() for _ in range(5)]
        ops = [x[1] for x in got]
        bodies = [x[2] for x in got]
        snap_ok = False
        if len(bodies) > 3 and bodies[3] == QUEST_SNAP342:
            dec = zlib.decompress(bodies[3])
            snap_ok = (len(dec) == 30004 and dec[0] == 0x30 and dec[1] == 0x75 and set(dec[2:]) == {0})
        check("M2.accept-quest-5packets-bytes", ops == [31, 345, 561, 342, 21]
              and bodies[0] == QUEST_ACK31 and bodies[1] == bytes(20) and bodies[2] == QUEST_NOTI561
              and snap_ok and bodies[4] == QUEST_OP21,
              f"ops={ops} ack={bodies[0].hex() if bodies else ''} op21={bodies[4].hex() if len(bodies) > 4 else ''} snap={snap_ok}")
        # ---------- M3: dungeon ----------
        g.send(15)
        # op15 ACK is 3B `01 01 00` (not 1B); op27 is 47 zero bytes (not the
        # 38B DungeonList). Both appear twice in the log (request=35 and 43).
        cls15, op15, body15 = g.recv()
        cls27, op27, body27 = g.recv()
        check("M3.enter-dungeon", op15 == 15 and cls15 == 1 and body15 == bytes([1, 1, 0])
              and op27 == 27 and body27 == bytes(47),
              f"op15 cls={cls15} body={body15.hex() if body15 else ''} op27 len={len(body27) if body27 else 0}")
        g.send(16, struct.pack("<I", 7115))  # dungeon id 7115 -> first room map 53127
        body28, body29 = g.drain_dungeon_entry("M3.dungeon-entry-45", char_id)
        # server seed is fixed 0x1F2E3D4C; patch it into the log reference
        ok2 = (body28 == OP28_38)
        ref29 = bytearray(OP29_53127); ref29[3:7] = struct.pack("<I", 0x1F2E3D4C)
        ok3 = (body29 == bytes(ref29))
        mid = struct.unpack_from("<I", body29, 14)[0] if body29 and len(body29) >= 18 else 0
        mons = []
        if body29 and len(body29) == 89:
            for i in range(3):
                o = 19 + i * 22
                a = struct.unpack_from("<H", body29, o + 6)[0]
                c = struct.unpack_from("<I", body29, o + 8)[0]
                lv = body29[o + 12]; mons.append((a, c, lv))
        check("M3.select-dungeon-startmap", ok2 and ok3 and mid == 53127 and mons == [(402, 62969, 1), (403, 62969, 1), (404, 62969, 1)], f"map={mid} mons={mons} op28={ok2} op29={ok3}")
        g.send(37)
        g.drain_finish_loading("M3.finish-loading-55")
        # Kills: op38 + op37 EXP + op1337 per kill. NO clear after room 1:
        # the tutorial has 4 rooms; the old code sent op31+op35 after 3
        # kills and the client teleported out with the tutorial unfinished.
        # op38 is 9B (S100 log): [U16 actor][U32 0][U8 0xFF][U16 0]; the
        # old 8B [U32 actor][U32 charId] could not be matched by the client,
        # so it never sent op43 after room 4 (room 3/4 op45 loop).
        # op1337 is 50B (S100 log, every kill, replaces the op40 the server
        # used to send -- S100 never sends op40): [0]=01 [2]=0x28 [6]=01
        # [14..17]=U32 counter 13+(k-1)*14 [23..25]=65 CD 1D, rest zeros.
        for k, actor in enumerate((402, 403, 404), start=1):
            g.send(39, struct.pack("<I", actor))
            cls, op, dbody = g.recv()
            okk = (op == 38 and dbody == struct.pack("<H", actor) + struct.pack("<I", 0) + bytes([0xFF]) + struct.pack("<H", 0))
            cls, op, ebody = g.recv()
            okk = okk and (op == 37 and ebody == exp_ref(46 * k))
            cls, op, rbody = g.recv()
            exp1337 = bytearray(50); exp1337[0] = 1; exp1337[2] = 0x28; exp1337[6] = 1
            exp1337[14:18] = struct.pack("<I", 13 + (k - 1) * 14)
            exp1337[23] = 0x65; exp1337[24] = 0xCD; exp1337[25] = 0x1D
            okk = okk and (op == 1337 and rbody == bytes(exp1337))
            check(f"M3.kill{k}", okk, f"actor={actor}")
        # op45 next room: room 2 (89B StartMap, map 53128, 405/406/407).
        g.send(45, struct.pack("<H", 1) + bytes(98))
        cls, op, b45 = g.recv()
        ok45 = (cls == 1 and op == 45 and b45 == bytes([1]))
        cls, op, b29 = g.recv()
        ok29 = (cls == 0 and op == 29 and len(b29) == 89 and b29[0] == 1 and b29[1] == 0)
        cls, op, b36 = g.recv()
        ok36 = (cls == 0 and op == 36 and len(b36) == 10)
        check("M3.next-room-45-2", ok45 and ok29 and ok36, f"ack={ok45} op29={ok29} len29={len(b29) if b29 else 0} fatigue={ok36}")
        # op43 in room 2: ACK + op39 + op14, NO op31 (only in last room).
        # op39 echoes the C2S first U16 (0x019F=415) into [0..1]; op14[9]
        # is 17 * op43 count (1st op43 -> 17). The room-3 cutscene + HP
        # potion depend on these values (user 2026-11-25 11:16).
        g.send(43, bytes.fromhex("9f01000000018d0380017d6bb8036a01491dae18"))
        cls, op, b43 = g.recv()
        ok43 = (cls == 1 and op == 43 and b43 == bytes([1]))
        cls, op, b39 = g.recv()
        ok39 = (cls == 0 and op == 39 and len(b39) == 55 and struct.unpack_from("<H", b39, 0)[0] == 415)
        cls, op, b14 = g.recv()
        ok14 = (cls == 0 and op == 14 and len(b14) == 156 and b14[9] == 17)
        check("M3.op43-room2-no-clear", ok43 and ok39 and ok14, f"ack={ok43} op39={ok39} op14={ok14}")
        # op45 to room 3 (177B) and room 4 (133B).
        # op143 in room 3 (S100 req=96): C2S 6B `00 26 00 00 00 01` ->
        # S2C class-1 12B + class-0 op13 464B (the room-3 clear trigger).
        # FreshRoot used to always reply 2B `01 00` (the dungeon-entry form),
        # so the live client never got the op13, never sent op43, and fell
        # back to op45 -- no clear, no cutscene, no potion (user 2026-11-25).
        for target, want_len in ((2, 177), (3, 133)):
            g.send(45, struct.pack("<H", target) + bytes(98))
            cls, op, b45 = g.recv()
            ok45 = (cls == 1 and op == 45 and b45 == bytes([1]))
            cls, op, b29 = g.recv()
            ok29 = (cls == 0 and op == 29 and len(b29) == want_len and b29[0] == target and b29[1] == 0)
            cls, op, b36 = g.recv()
            ok36 = (cls == 0 and op == 36 and len(b36) == 10)
            check(f"M3.next-room-45-{target + 1}", ok45 and ok29 and ok36, f"ack={ok45} len29={len(b29) if b29 else 0} want={want_len}")
            if target == 2:
                g.send(143, bytes.fromhex("002600000001"))
                cls, op, t143 = g.recv()
                ok143 = (cls == 1 and op == 143 and t143 == bytes.fromhex("010103001A21000001000000"))
                cls, op, t13 = g.recv()
                exp13 = bytearray(464)
                for _i, _v in ((3, 3), (158, 1), (160, 1), (311, 3), (313, 26), (314, 33), (317, 1)):
                    exp13[_i] = _v
                ok13 = (cls == 0 and op == 13 and t13 == bytes(exp13))
                check("M3.op143-room3-12b-op13", ok143 and ok13, f"op143={ok143} op13={ok13} len13={len(t13) if t13 else 0}")
                # Kill actor 412 in room 3: S100 sends a 170B op38 (not 9B)
                # for this kill -- it is the trigger for the client to send
                # op43. [0..1]=actor 412, [4..5]=echo 415, [8]=counter 1,
                # [14]=0x12, [161]=FF [162]=FF [163]=char Id [167]=FF, rest
                # zeros. FreshRoot sent 9B for every kill, so the client
                # never got the clear trigger and never sent op43 (live
                # 2026-11-25). The room-3 actor is 412 in the FRESH S100
                # log (old log: 410); [163] is the probe char Id (1 here).
                g.send(39, struct.pack("<I", 412))
                cls, op, c38 = g.recv()
                exp170 = bytearray(170)
                exp170[0:2] = struct.pack("<H", 412); exp170[2] = 1
                exp170[4:6] = struct.pack("<H", 415); exp170[8] = 1; exp170[14] = 0x12
                exp170[161] = 0xFF; exp170[162] = 0xFF; exp170[163] = char_id; exp170[167] = 0xFF
                ok170 = (cls == 0 and op == 38 and c38 == bytes(exp170))
                cls, op, ebody = g.recv()
                ok170 = ok170 and (op == 37)
                cls, op, rbody = g.recv()
                ok170 = ok170 and (op == 1337 and len(rbody) == 50)
                check("M3.kill412-clear170", ok170, f"op38={op} len38={len(c38) if c38 else 0}")
        # op43 in room 4: S100 sends op31 ONLY on the 3rd op43 of the run
        # (req=114), NOT on the 1st room-4 op43 (req=110). Evidence (S100
        # log, checked 2026-11-25 12:20): req=110 -> op43+op39+op14, NO
        # op31; req=114 -> op43+op39+op14+op31. The old probe expected op31
        # on the 1st room-4 op43, matching the old buggy `Room==3` gate
        # that kicked the live player to town with monsters still alive
        # (user 2026-11-25 12:19). Now: 2nd op43 -> op14[9]=34, no op31;
        # 3rd op43 -> op14[9]=51, op31.
        # 2nd op43 uses a DIFFERENT drop objectKey (S100 req=110: obj 422,
        # total 34). The old probe replayed the req=97 body (obj 415) three
        # times; that contradicts S100's consume-drop rule (a picked drop
        # cannot be picked again) and the gold/cera fix dedups by objectKey.
        # Real client pickups always carry distinct keys (415/422/421).
        g.send(43, bytes.fromhex("a601000000013e0225015e402c021c0193621b06"))
        cls, op, b43 = g.recv()
        ok43 = (cls == 1 and op == 43 and b43 == bytes([1]))
        cls, op, b39 = g.recv()
        ok39 = (cls == 0 and op == 39 and len(b39) == 55 and struct.unpack_from("<H", b39, 0)[0] == 422)
        cls, op, b14 = g.recv()
        ok14 = (cls == 0 and op == 14 and len(b14) == 156 and b14[9] == 34)
        check("M3.op43-room4-first-no-clear", ok43 and ok39 and ok14, f"ack={ok43} op39={ok39} op14={ok14}")
        # 3rd op43: S100 req=114 body (obj 421), total 51 + op31. Same
        # distinct-key note as above (old probe replayed obj 415).
        g.send(43, bytes.fromhex("a5010000000165035001b85e9103610152126708"))
        cls, op, b43 = g.recv()
        ok43 = (cls == 1 and op == 43 and b43 == bytes([1]))
        cls, op, b39 = g.recv()
        ok39 = (cls == 0 and op == 39 and len(b39) == 55 and struct.unpack_from("<H", b39, 0)[0] == 421)
        cls, op, b14 = g.recv()
        ok14 = (cls == 0 and op == 14 and len(b14) == 156 and b14[9] == 51)
        cls, op, b31 = g.recv()
        ok31 = (cls == 0 and op == 31 and b31 == bytes([0]))
        check("M3.op43-room4-clear31", ok43 and ok39 and ok14 and ok31, f"ack={ok43} op39={ok39} op14={ok14} op31={ok31}")
        # op46 clear: 3B zeros.
        g.send(46, bytes.fromhex("004f000101000500000063630000000003000000fbffffff8006000079060000860600009506000009010000008e1300004d71e538"))
        cls, op, b46 = g.recv()
        check("M3.op46-clear", cls == 1 and op == 46 and b46 == bytes([0, 0, 0]), f"cls={cls} op={op} body={b46.hex() if b46 else None}")
        # op42 exit: town-entry sequence + ACK. op561 here is the ACTIVE
        # list: the character accepted 3145 in M2, so it is the 10B
        # QUEST_NOTI561, not the 4B zeros of the S100 log's return-to-
        # town (req 121, where that character had accepted nothing yet).
        g.send(42)
        want42 = [(23, 13), (24, 16), (2086, 4), (1734, 46), (345, 20), (561, 10), (342, 55), (21, 16)]
        ok42 = True
        for wop, wlen in want42:
            cls, op, bb = g.recv()
            ok42 = ok42 and (op == wop and len(bb) == wlen)
        cls, op, b42 = g.recv()
        ok42 = ok42 and (cls == 1 and op == 42 and b42 == bytes([1]))
        check("M3.op42-exit", ok42, f"seq_ok={ok42}")
        # Tutorial-finished flag: after clearing all 4 rooms (op46/op42 with
        # Room==3) the character must be marked finished. Return to the
        # select screen (op7) and re-select (op4): the ACK must now be the
        # NORMAL form ([227]=1, [228]=31), so the client goes straight to
        # the Seria room instead of re-entering the tutorial.
        g.send(7)
        g.expect("M3.return-ack", 7, want_cls=1)
        g.expect("M3.return-roster", 2)
        g.drain_burst_named("M3.return-roster-burst", "advtest")
        g.send(4, struct.pack("<H", 0))
        b4 = g.expect("M3.reselect-ack", 4, want_cls=1)
        # Finished character: 247B ACK with flag 31 (2026-11-25 18:41).
        # Correct offsets (decompile CharacterPackets.Select, verified
        # against the template: U32(38) at [231] => flag count at [236],
        # first flag at [237]). The 12:07 [227]/[228] patch was wrong
        # (zero padding) and is NOT what is sent now.
        check("M3.reselect-ack-247-finished", b4 is not None and len(b4) == 247 and b4[236] == 1 and b4[237] == 31,
              f"len={len(b4) if b4 else 0} b236={b4[236] if b4 and len(b4) > 236 else None} b237={b4[237] if b4 and len(b4) > 237 else None}")
        # Reselect after finishing the tutorial: the character accepted
        # 3145 in M2, so the select burst's op561 is the 10B Active
        # list (QUEST_NOTI561), not the 4B zeros of a fresh character.
        g.drain_select_burst("M3.reselect-burst-35", char_id, op561=QUEST_NOTI561)
        # Finished character: the server also sends one extra town-variant
        # op19 (73B) right after the select burst (2026-11-25 21:05 --
        # the client enters town directly on the flag-31 path without
        # op16/op36, so without it the K window shows all skills Lv.0).
        # Drain it here so it does not pollute M4's reads on this conn.
        b19 = g.expect("M3.reselect-op19-direct", 19)
        check("M3.reselect-op19-direct-73", b19 is not None and len(b19) == 73,
              f"len={len(b19) if b19 else 0}")
        # Plus the two empty warehouse containers sent next to op19
        # (2026-11-25 21:16): op13 container 2 (personal, 6B) and
        # container 12 (account, 9B). The chest opens both; the client
        # has neither without these (S100 never sends them either).
        bc2 = g.expect("M3.reselect-cargo2-direct", 13)
        check("M3.reselect-cargo2-direct-6", bc2 is not None and bc2 == bytes([2, 8, 0, 0, 0, 0]),
              f"body={bc2.hex() if bc2 else None}")
        bc12 = g.expect("M3.reselect-cargo12-direct", 13)
        check("M3.reselect-cargo12-direct-9", bc12 is not None and bc12 == bytes([12, 0, 0, 0, 0, 0, 0, 0, 0]),
              f"body={bc12.hex() if bc12 else None}")
        # Direct-entry tail also carries the town op2-549 (894B, the 6
        # starter pieces) + the main op13 right after cargo12 (2026-11-27
        # issue 1b: the 549 used to arrive only with the lazy C2S-op2
        # trigger, so a direct-entry character's equipment appeared ~6s
        # late; S100's town burst sends op2-549 + op13-main immediately
        # on entry). Drain them here so they do not pollute M4's reads.
        b549 = g.expect("M3.reselect-op2-549-direct", 2)
        check("M3.reselect-op2-549-direct-894", b549 is not None and len(b549) == 894 and b549[133] == 6,
              f"len={len(b549) if b549 else 0} count133={b549[133] if b549 and len(b549) > 133 else None}")
        b13d = g.expect("M3.reselect-op13-main-direct", 13)
        check("M3.reselect-op13-main-direct-464", b13d is not None and len(b13d) == 464,
              f"len={len(b13d) if b13d else 0}")
        # ---------- M4: party ----------
        g2 = GameConn()
        # No hello on connect (see M1); second connection = peer 2.
        g2.send(1, login_body("testuser2"))
        cls, op, body = g2.recv()
        check("M4.login2-54", cls == 1 and op == 1 and body == login54_ref(2),
              f"cls={cls} op={op} body={len(body)} equal={body == login54_ref(2)}")
        g2.send(8); g2.expect("M4.roster2-empty", 2)
        g2.drain_burst("M4.roster2-empty-burst")
        g2.send(5, bytes([0]) + struct.pack("<I", 8) + b"TestMage" + struct.pack("<I", 0) + struct.pack("<H", 0) + bytes([0xFF, 0]) + struct.pack("<I", 0))
        b2 = g2.expect("M4.create2-ack", 5, want_cls=1); g2.expect("M4.roster2-after-create", 2)
        char_id2 = struct.unpack_from("<H", b2, 1)[0] if b2 else 0
        g2.drain_burst("M4.roster2-after-create-burst")
        g2.send(4, struct.pack("<H", 0))
        b2 = g2.expect("M4.select2-ack", 4, want_cls=1)
        check("M4.select2-ack-246", b2 is not None and len(b2) == 246 and b2[227] == 0,
              f"len={len(b2) if b2 else 0}")
        g2.drain_select_burst("M4.select2-burst-35", char_id2)
        g2.send(12, struct.pack("<I", 0))
        g2.expect("M4.party-create-ack", 12, want_cls=1)
        cls, op, body = g2.recv()
        pid = struct.unpack_from("<I", body, 0)[0] if op == 9 else 0
        cnt = struct.unpack_from("<I", body, 4)[0] if op == 9 else -1
        check("M4.party-create", op == 9 and pid > 0 and cnt == 1, f"party={pid} count={cnt}")
        g.send(12, struct.pack("<I", pid))
        g.expect("M4.party-join-ack", 12, want_cls=1)
        cls, op, body = g.recv()
        cnt = struct.unpack_from("<I", body, 4)[0] if op == 9 else -1
        check("M4.party-join-count2", op == 9 and cnt == 2, f"count={cnt}")
        g.send(166)
        cls, op, body = g.recv()
        cnt = struct.unpack_from("<I", body, 4)[0] if op == 153 else -1
        check("M4.party-realtime153", op == 153 and cnt == 2, f"count={cnt}")
        # NOTE (2026-11-25 17:57): the dungeon entry uses g2 (char 2, fresh),
        # NOT g (char 1). g finished the tutorial in M3 (op46 marked it), so
        # op16 with 7115 now redirects g to town (the tutorial-finished
        # redirect, done at op16 per the M3 note above) and g would get the
        # town burst instead of the dungeon burst. g2 has not done the
        # tutorial, so it enters the dungeon normally.
        g2.send(16, struct.pack("<I", 7115))
        body28, body29 = g2.drain_dungeon_entry("M4.party-dungeon-entry-45", char_id2)
        # S100's op29 has no partyCount field (old check read the trailer as a
        # count); the whole 89B body is identical to the solo run.
        ref29 = bytearray(OP29_53127); ref29[3:7] = struct.pack("<I", 0x1F2E3D4C)
        okk2 = (body28 == OP28_38)
        okk3 = (body29 == bytes(ref29))
        check("M4.party-dungeon-startmap-bytes", okk2 and okk3, f"op28={okk2} op29={okk3}")
        g2.send(13)
        ops = [g2.recv()[1] for _ in range(3)]
        check("M4.party-leave", ops == [13, 9, 10], f"ops={ops}")
        g.send(105)
        cls, op, body = g.recv()
        cnt = struct.unpack_from("<I", body, 4)[0] if op == 9 else -1
        check("M4.party-status-count1", op == 9 and cnt == 1, f"count={cnt}")
        # cleanup: delete chars (op6 is name-based: [U16 0][U32 len][GBK name]).
        g.send(6, struct.pack("<H", 0) + struct.pack("<I", 4) + b"test")
        g.expect("M1.delete-ack", 6, want_cls=1); g.expect("M1.roster-after-delete", 2)
        g.drain_burst_named("M1.roster-after-delete-burst", "advtest")
        # op3 EXIT (S100 log req=223): C2S 1B `00` -> S2C class-1 1B `01`,
        # then the server closes the connection (结束游戏).
        g.send(3, b"\x00")
        cls, op, body = g.recv()
        check("M1.exit-ack", cls == 1 and op == 3 and body == b"\x01",
              f"cls={cls} op={op} body={body.hex() if body else ''}")
        try:
            extra = g.recv()
            check("M1.exit-close", extra is None or extra == (None, None, None),
                  f"extra={extra}")
        except Exception:
            check("M1.exit-close", True, "recv raised (closed)")
        g.close(); g2.close()
        return 0
    finally:
        proc.terminate()
        try: proc.wait(timeout=10)
        except Exception: proc.kill()
        fails = [r for r in RESULTS if not r[1]]
        print(f"\nTOTAL {len(RESULTS)} PASS {len(RESULTS)-len(fails)} FAIL {len(fails)}")
        for n, ok, d in fails: print("FAILED:", n, d)
        return 1 if fails else 0

if __name__ == "__main__":
    try:
        sys.exit(main())
    except Exception as e:
        import traceback; traceback.print_exc()
        print("PROBE CRASH:", e)
        sys.exit(2)
