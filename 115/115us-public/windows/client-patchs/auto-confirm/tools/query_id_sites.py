# [115US-NEW:auto-confirm] 二开新增（上游基线无此文件）
# 查询指定 id 的全部查表调用点（用于最终裁决白名单）
import struct, sys

EXE = r"d:\DFO\115US\115US天青整合\天青整合115us\115us\client\DFO.exe"
TARGET_RVA = 0x723C170
IDS = [int(x, 0) for x in sys.argv[1:]]

data = open(EXE, "rb").read()
pe_off = struct.unpack_from("<I", data, 0x3C)[0]
opt = pe_off + 24
image_base = struct.unpack_from("<Q", data, opt+24)[0]
opt_size = struct.unpack_from("<H", data, pe_off+20)[0]
nsec = struct.unpack_from("<H", data, pe_off+6)[0]
sec_off = opt + opt_size
secs = []
for i in range(nsec):
    o = sec_off + i*40
    vsize, vaddr, rsize, raddr = struct.unpack_from("<IIII", data, o+8)
    chars = struct.unpack_from("<I", data, o+36)[0]
    secs.append((vaddr, vsize, raddr, rsize, chars))

found = {i: [] for i in IDS}
for vaddr, vsize, raddr, rsize, chars in secs:
    if not (chars & 0x20000000):
        continue
    seg = data[raddr:raddr+rsize]
    for i in range(len(seg)-5):
        if seg[i] == 0xE8:
            rel = struct.unpack_from("<i", seg, i+1)[0]
            if vaddr + i + 5 + rel == TARGET_RVA:
                back = seg[max(0, i-32):i]
                imm = None
                for j in range(len(back)-5, -1, -1):
                    if back[j] in (0xB9, 0xBA):
                        imm = struct.unpack_from("<I", back, j+1)[0]
                        break
                if imm in found:
                    found[imm].append(image_base + vaddr + i)

for i in IDS:
    print("%#x(%d): %s" % (i, i, " ".join("%#x" % s for s in found[i]) or "无调用点"))
