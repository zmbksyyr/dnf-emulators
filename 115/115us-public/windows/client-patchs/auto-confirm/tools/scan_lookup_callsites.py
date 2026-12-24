# [115US-NEW:auto-confirm] 二开新增（上游基线无此文件）
# 扫描 DFO.exe 中所有 call 0x14723C170（dstr 查找函数）的调用点，并提取 phrase_id 参数
import struct, sys

EXE = r"d:\DFO\115US\115US天青整合\天青整合115us\115us\client\DFO.exe"
TARGET_VA = 0x14723C170

data = open(EXE, "rb").read()
pe_off = struct.unpack_from("<I", data, 0x3C)[0]
assert data[pe_off:pe_off+4] == b"PE\0\0"
nsec = struct.unpack_from("<H", data, pe_off+6)[0]
opt_size = struct.unpack_from("<H", data, pe_off+20)[0]
opt = pe_off + 24
image_base = struct.unpack_from("<Q", data, opt+24)[0]
sec_off = opt + opt_size
secs = []
for i in range(nsec):
    o = sec_off + i*40
    name = data[o:o+8].rstrip(b"\0").decode("ascii", "replace")
    vsize, vaddr, rsize, raddr = struct.unpack_from("<IIII", data, o+8)
    chars = struct.unpack_from("<I", data, o+36)[0]
    secs.append((name, vaddr, vsize, raddr, rsize, chars))

print("image_base = %#x" % image_base)
for s in secs:
    print("  %-8s va=%#010x vsize=%#010x raw=%#010x rsize=%#010x chars=%#x" % s)

target_rva = TARGET_VA - image_base

def va_to_off(va):
    rva = va - image_base
    for name, vaddr, vsize, raddr, rsize, chars in secs:
        if vaddr <= rva < vaddr + max(vsize, rsize):
            return raddr + (rva - vaddr)
    return None

# 1) 目标函数入口字节（trampoline 设计用）
foff = va_to_off(TARGET_VA)
print("\ntarget file offset = %#x" % foff)
print("prologue bytes:", data[foff:foff+32].hex(" "))

# 2) 全代码段扫 E8 rel32 调用目标
hits = []
for name, vaddr, vsize, raddr, rsize, chars in secs:
    if not (chars & 0x20000000):  # IMAGE_SCN_MEM_EXECUTE
        continue
    seg = data[raddr:raddr+rsize]
    for i in range(len(seg)-5):
        if seg[i] == 0xE8:
            rel = struct.unpack_from("<i", seg, i+1)[0]
            site_rva = vaddr + i
            dest = site_rva + 5 + rel
            if dest == target_rva:
                hits.append(site_rva)

print("\ncall sites of %#x: %d" % (TARGET_VA, len(hits)))

# 3) 每个调用点回溯 32 字节找 mov ecx/edx/rcx/rdx, imm32
known = {
    100086308: "delete character", 101036787: "Use on this character",
    7621: "Delete Now", 13274: "Issue Weapon", 19047: "Leave#1", 21255: "Leave#2",
    36667: "Leave#3", 101037730: "Leave#4", 400000067: "sell now(prompt?)",
    100088370: "Transfer Now(prompt?)", 100088590: "Enchantment(prompt?)",
    101033009: "Del reinforce(prompt?)", 101034333: "Proceed#1", 101034335: "Proceed#2",
    101035469: "Change Stats", 101035949: "useupgradematerial(prompt?)",
    101035223: "X#1", 101038712: "X#2", 400002044: "X#3", 75276: "x",
}
for site in hits:
    f = va_to_off(image_base + site)
    back = data[max(0, f-32):f]
    imm = None
    # 从后往前找最后一个 B9/BA imm32 或 48 C7 Cx imm32
    for j in range(len(back)-5, -1, -1):
        if back[j] in (0xB9, 0xBA):
            imm = struct.unpack_from("<I", back, j+1)[0]
            break
        if back[j] == 0x48 and back[j+1] in (0xC7,) and back[j+2] in (0xC1, 0xC2):
            imm = struct.unpack_from("<i", back, j+3)[0] & 0xFFFFFFFF
            break
    tag = known.get(imm, "")
    print("  site va=%#x  imm=%s  %s" % (image_base + site, ("%#x(%d)" % (imm, imm)) if imm is not None else "??", tag))
