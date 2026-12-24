# [115US-NEW:auto-confirm] 二开新增（上游基线无此文件）
# 对每个候选调用点分类：回溯找 call [reg+0x2A8]（取编辑框文本），判定是否为确认比对现场
import struct

EXE = r"d:\DFO\115US\115US天青整合\天青整合115us\115us\client\DFO.exe"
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
    secs.append((vaddr, vsize, raddr, rsize))

def va_to_off(va):
    rva = va - image_base
    for vaddr, vsize, raddr, rsize in secs:
        if vaddr <= rva < vaddr + max(vsize, rsize):
            return raddr + (rva - vaddr)
    return None

SITES = [
    (0x1411f7cbf, "delete character"),
    (0x14045b520, "Use on this character #A"),
    (0x14045b536, "Use on this character #B"),
    (0x1407510fa, "Use on this character #C (参考补丁区)"),
    (0x14075111e, "Use on this character #D (参考补丁区)"),
    (0x1429ed14d, "Delete Now #A"),
    (0x1467bd5f1, "Delete Now #B"),
    (0x1468095db, "Leave#1 A"),
    (0x1468097f9, "Leave#1 B"),
    (0x14587c7bb, "Leave#2 A"),
    (0x1458dfa4e, "Leave#2 B"),
    (0x146cd2d0f, "Leave#2 C"),
    (0x1451b8706, "Leave#3"),
    (0x141908be1, "Del reinforce/amplify"),
    (0x144069351, "Proceed#1"),
    (0x1440693f9, "Proceed#2"),
    (0x141908d3f, "Change Stats"),
    (0x146e4efb8, "X#1"),
]

# call [reg+0x2A8] 的机器码形态：FF 9x A8 02 00 00（ModRM mod=10 reg=5(=call) rm=reg, disp32=0x2A8）
# 也包括 REX 前缀 41 FF 9x（r8-r15）
def find_vt_call(back):
    for j in range(len(back)-6):
        if back[j] == 0xFF and (back[j+1] & 0xF8) == 0x90 and back[j+2:j+6] == b"\xa8\x02\x00\x00":
            return len(back) - j  # 距离调用点的字节数
        if back[j] == 0x41 and back[j+1] == 0xFF and (back[j+2] & 0xF8) == 0x90 and back[j+3:j+7] == b"\xa8\x02\x00\x00":
            return len(back) - j
    return None

for va, tag in SITES:
    f = va_to_off(va)
    back = data[max(0, f-96):f]
    d = find_vt_call(back)
    verdict = ("★ 比对现场（前 %d 字节有 call [reg+2A8]）" % d) if d else "  无 vtable 取文本调用（疑为标签/提示用途）"
    print("%#x  %-36s %s" % (va, tag, verdict))
