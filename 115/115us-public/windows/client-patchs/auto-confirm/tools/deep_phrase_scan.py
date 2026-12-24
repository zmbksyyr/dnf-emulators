# [115US-NEW:auto-confirm] 二开新增（上游基线无此文件）
# 全族确认框深挖：对给定「提示语/上下文 id」，找其调用点邻域内的全部查表调用，
# 挖出同函数的「比对短语 id」；再反向列出候选短语 id 的全部调用点用于甄别。
import struct

EXE = r"d:\DFO\115US\115US天青整合\天青整合115us\115us\client\DFO.exe"
TARGET_RVA = 0x723C170  # 查表函数 RVA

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

def va_to_off(va):
    rva = va - image_base
    for vaddr, vsize, raddr, rsize, chars in secs:
        if vaddr <= rva < vaddr + max(vsize, rsize):
            return raddr + (rva - vaddr)
    return None

# 1) 全代码段扫一遍查表调用，记录 (site_rva, imm)
calls = []  # (site_rva, imm or None)
for vaddr, vsize, raddr, rsize, chars in secs:
    if not (chars & 0x20000000):
        continue
    seg = data[raddr:raddr+rsize]
    for i in range(len(seg)-5):
        if seg[i] == 0xE8:
            rel = struct.unpack_from("<i", seg, i+1)[0]
            if vaddr + i + 5 + rel == TARGET_RVA:
                site = vaddr + i
                imm = None
                back = seg[max(0, i-32):i]
                for j in range(len(back)-5, -1, -1):
                    if back[j] in (0xB9, 0xBA):
                        imm = struct.unpack_from("<I", back, j+1)[0]
                        break
                calls.append((site, imm))

calls.sort()
sites = [c[0] for c in calls]
print("total lookup calls:", len(calls))

import bisect
def neighbors(site_rva, radius=0x200):
    lo = bisect.bisect_left(sites, site_rva - radius)
    hi = bisect.bisect_right(sites, site_rva + radius)
    return calls[lo:hi]

PROMPTS = {
    100086296: "无增幅保护券警告", 100086297: "无装备保护警告(截图同款)",
    101034611: "通用模板 To continue, enter",
    74075: "高值出售 do it now", 74076: "高值分解 do it now", 74077: "高值丢弃 do it now",
    101035335: "星群激活 Activate Starfield",
    101035345: "雾核罐 use mist gear pot", 101035347: "雾核罐 Use Mist Gear Pot",
    101035498: "增幅 Amplify", 101035500: "强化 Reinforce#1", 101035502: "强化 Reinforce#2",
    101035606: "继续 Continue", 400003188: "晋升 Promote",
    101034333: "增幅失败销毁 Proceed提示", 101034335: "强化失败销毁 Proceed提示",
    101033009: "删除强化/增幅提示", 100088590: "附魔覆盖提示",
    100088370: "属性转移 Transfer Now", 101035469: "变换属性 Change Stats",
    101035947: "LOUNGE建卡 %s", 101035949: "LOUNGE升级 useupgradematerial",
    101039360: "誓约 oath", 400000067: "出售 sell now",
    13273: "领取武器提示", 19046: "Leave 提示",
}

phrase_candidates = {}  # imm -> set of prompt ids nearby
for pid, tag in PROMPTS.items():
    my_sites = [s for s, imm in calls if imm == pid]
    print("\n=== %d (%s): %d 个调用点 ===" % (pid, tag, len(my_sites)))
    for s in my_sites:
        print("  site=%#x 邻域查表调用:" % (image_base + s))
        for ns, nimm in neighbors(s):
            if ns == s:
                continue
            print("    %+7d  site=%#x imm=%s" % (ns - s, image_base + ns,
                  ("%#x(%d)" % (nimm, nimm)) if nimm is not None else "??"))
            if nimm is not None and nimm not in PROMPTS:
                phrase_candidates.setdefault(nimm, set()).add(pid)

print("\n\n===== 候选比对短语 id（邻域内出现且自身不是提示语）=====")
for imm, srcs in sorted(phrase_candidates.items()):
    my = [s for s, i2 in calls if i2 == imm]
    print("id=%#x(%d) 出现于提示语 %s 邻域；自身全部调用点 %d 个:" %
          (imm, imm, sorted(srcs), len(my)))
    for s in my:
        print("    site=%#x" % (image_base + s))
