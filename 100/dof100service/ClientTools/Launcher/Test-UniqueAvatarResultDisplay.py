"""Synthetic Win64 UAV1 adapter checks. Never opens a game process."""
import pathlib,re,struct
from unicorn import Uc,UC_ARCH_X86,UC_MODE_64,UC_HOOK_CODE
from unicorn.x86_const import *
source=pathlib.Path(__file__).with_name("UniqueAvatarResultDisplay.cs").read_text(encoding="utf-8-sig")
code=bytes.fromhex(re.search(r'UniqueAvatarResultAbilityCode="([A-F0-9]+)"',source)[1])
for sentinel,address in [(0x11,0x200000),(0x22,0x305000),(0x33,0x305008),(0x44,0x202000),(0x55,0x203000),(0x66,0x204000),(0x77,0x205000),(0x88,0x206000),(0x99,0x202100),(0xaa,0x202300)]:
 code=code.replace(bytes([sentinel])*8,struct.pack("<Q",address))
assert 0x33B1799+5+struct.unpack("<i",bytes.fromhex("122FBAFD"))[0]==0xF546B0
regs=[UC_X86_REG_RBX,UC_X86_REG_RBP,UC_X86_REG_RSI,UC_X86_REG_RDI,UC_X86_REG_R12,UC_X86_REG_R13,UC_X86_REG_R14,UC_X86_REG_R15]
checks=0
for alignment in [0,4,8,12,1]:
 for ability in [0,1,2,4,20,90,254,255]:
  for tab in [-1,0,1,2,3]:
   for fault in [None,"legacy","reject","reward","length","magic","cursor","tab","model","selection","control","template","item","vtable","getter","createGetter","slotGetter","refresh"]:
    emu=Uc(UC_ARCH_X86,UC_MODE_64)
    for start in [0x100000,0x200000,0x300000,0x600000]:emu.mem_map(start,0x10000)
    emu.mem_write(0x100000,code);emu.mem_write(0x200000,b"\xc3")

    for off in [0,0xa0,0x140,0x1e0,0x280]:emu.mem_write(0x206000+off,b"\xc3")
    emu.mem_write(0x203000,bytes.fromhex("668991FA050000C3"))
    def ptr(at,value):emu.mem_write(at,struct.pack("<Q",value))
    def integer(at,value):emu.mem_write(at,struct.pack("<i",value))
    def readint(at):return struct.unpack("<i",emu.mem_read(at,4))[0]
    window=0x300000;control=0x306000;item=0x308000+alignment
    ptr(window+0x3d0,0 if fault=="tab" else 0x301000)
    ptr(0x301478,0 if fault=="model" else 0x302000)
    ptr(0x302020,0 if fault=="selection" else 0x303000)
    integer(0x303464,tab)
    for off in [0x4e0,0x590,0x620]:ptr(window+off,0 if fault=="control" else control)
    ptr(0x309340,0x202200 if fault=="createGetter" else 0x202100)
    emu.mem_write(0x202100,bytes.fromhex("488D8158120000C3"))
    ptr(0x309328,0x202200 if fault=="slotGetter" else 0x202300);emu.mem_write(0x202300,bytes.fromhex("488D81E0090000C3"))
    ptr(0x309348,0x202200);emu.mem_write(0x202200,bytes.fromhex("488D8148080000C3"))
    integer(control+0x450,999 if fault=="template" else 405550180)
    ptr(control+0x468,0 if fault=="item" else item)
    ptr(item,0 if fault=="vtable" else 0x309000)
    ptr(0x309060,0 if fault=="getter" else 0x202000)
    ptr(0x3093d0,0 if fault=="refresh" else 0x204000 if tab!=0 else 0x205000)
    for method in [0x204000,0x205000]:emu.mem_write(method,bytes.fromhex("8991B8160000448981B4160000C3"))
    integer(0x305000,0 if fault=="legacy" else 5 if fault=="length" else 6)
    ptr(0x305008,0 if fault=="cursor" else 0x304000)
    emu.mem_write(0x304000,struct.pack("<IH",0 if fault=="magic" else 0x31564155,ability))
    stack=0x608008;ptr(stack,0x101000);integer(stack+0x28,1)
    emu.reg_write(UC_X86_REG_RSP,stack);emu.reg_write(UC_X86_REG_RCX,window)
    emu.reg_write(UC_X86_REG_RDX,1 if fault=="reject" else 0)
    emu.reg_write(UC_X86_REG_R8,0 if fault=="reward" else 1)
    emu.reg_write(UC_X86_REG_R9,405550180)
    for i,reg in enumerate(regs):emu.reg_write(reg,0x12340000+i)
    called=[];refreshed=[];written=[]
    def hook(uc,address,size,data):
     if address in [0x206000,0x2060a0,0x206140,0x2061e0,0x206280]:
      slot=uc.reg_read(UC_X86_REG_RCX)
      assert slot in [item+0xef8,item+0x1280]
      assert uc.reg_read(UC_X86_REG_R8)==slot+4
      assert readint(uc.reg_read(UC_X86_REG_RDX))==ability
      assert uc.reg_read(UC_X86_REG_RSP)%16==8
      expected_writer={0:0xa0,4:0x140,8:0x1e0,12:0x280}.get(slot%16,0)
      assert address==0x206000+expected_writer
      integer(slot+4,ability);written.append(1)
      uc.reg_write(UC_X86_REG_RAX,0xdeadbeef)
      return
     if address in [0x204000,0x205000]:
      assert uc.reg_read(UC_X86_REG_RCX)==item
      assert uc.reg_read(UC_X86_REG_RDX)==ability
      assert uc.reg_read(UC_X86_REG_R8)==0xffffffff
      assert uc.reg_read(UC_X86_REG_R9)==1
      assert uc.reg_read(UC_X86_REG_RSP)%16==8
      refreshed.append(1);return
     if address!=0x200000:return
     sp=uc.reg_read(UC_X86_REG_RSP)
     assert sp%16==8
     assert uc.reg_read(UC_X86_REG_RCX)==window
     assert uc.reg_read(UC_X86_REG_RDX)==(1 if fault=="reject" else 0)
     assert uc.reg_read(UC_X86_REG_R8)==(0 if fault=="reward" else 1)
     assert uc.reg_read(UC_X86_REG_R9)==405550180
     assert readint(sp+0x28)==1
     uc.mem_write(item+0xa8,b"\x77")
     uc.mem_write(item+0x5f8,bytes.fromhex("AABB0100CCDD"))
     integer(item+0xef8,0x3456789a);integer(item+0xefc,1);integer(item+0x870,0x23456789);integer(item+0x874,-1);integer(item+0x1280,0x12345678);integer(item+0x1284,-1)
     integer(item+0x16b4,-1);integer(item+0x16b8,16)
     uc.reg_write(UC_X86_REG_RAX,0xabcdef);called.append(1)
    emu.hook_add(UC_HOOK_CODE,hook)
    emu.emu_start(0x100000,0x101000,count=300)
    parsed=ability<255 and fault not in ["legacy","reject","reward","length","magic","cursor"]
    expected=ability if parsed and tab in [0,1,2] and fault not in ["tab","model","selection","control","template","item","vtable","getter","createGetter","slotGetter","refresh"] else 1
    assert struct.unpack("<H",emu.mem_read(item+0x5fa,2))[0]==expected,(ability,tab,fault,expected)
    changed=parsed and tab in [0,1,2] and fault not in ["tab","model","selection","control","template","item","vtable","getter","createGetter","slotGetter","refresh"]
    assert readint(item+0x16b8)==(ability if changed else 16)
    assert readint(item+0x16b4)==-1
    assert len(refreshed)==(1 if changed else 0)
    assert len(written)==(2 if changed else 0)
    assert readint(item+0xefc)==(ability if changed else 1)
    assert readint(item+0xef8)==0x3456789a
    assert readint(item+0x1284)==(ability if changed else -1)
    assert readint(item+0x1280)==0x12345678;assert readint(item+0x870)==0x23456789;assert readint(item+0x874)==-1
    assert emu.mem_read(item+0xa8,1)[0]==0x77
    assert emu.mem_read(item+0x5f8,2)==bytes.fromhex("AABB") and emu.mem_read(item+0x5fc,2)==bytes.fromhex("CCDD")
    assert readint(0x305000)==(0 if parsed or fault=="legacy" else 5 if fault=="length" else 6)
    assert len(called)==1 and emu.reg_read(UC_X86_REG_RAX)==0xabcdef
    assert emu.reg_read(UC_X86_REG_RSP)==stack+8
    for i,reg in enumerate(regs):assert emu.reg_read(reg)==0x12340000+i
    checks+=1
print(f"PASS UAV1 preview adapter: {checks} paths; legacy/reject/reward, invalid tails, nulls, all tabs, tooltip avatar data plus CreateData writer dispatch for five alignments and Win64 ABI")
launcher=pathlib.Path(__file__).with_name("Launcher.cs").read_text(encoding="utf-8-sig")
assert "if(target.GameCodec)TryPatchUniqueAvatarReset(target);" in launcher
monitor=pathlib.Path(__file__).with_name("LocalBackgroundRuntime.cs").read_text(encoding="utf-8-sig")
assert "    TryPatchUniqueAvatarResultDisplay(target);" in monitor
assert "target.UniqueAvatarDisplayNextAttempt=Clock.ElapsedMilliseconds+100;" in source
assert "0xF56199" not in source
print("PASS installation retry and removal of obsolete selection guard")

# Matched AF044 image, RVA04B0AED6..04B0AF60; live byte identity checked
# while the user held the correct inventory tooltip. Qualification and native
# protected-I32 decoding are isolated; the actual reader instructions select
# the field. This is distinct from checking only the adapter's own copies.
tooltip_read=bytes.fromhex("40387424600F84D4010000498BCDE877CB780084C00F84BF010000498D8D18050000488D51044C8BC14183E00F74434983F804742F4983F808741B4983F80C4C8D859C0600007407E8AD5B5600EB2FE8965D5600EB284C8D859C060000E8185D5600EB1A4C8D859C060000E89A5C5600EB0C4C8D859C060000E81C5C56008B959C060000899528070000")
for stored,other in [(1,20),(0,0),(1,1),(2,2),(4,4),(20,20),(90,90),(254,254)]:
 u=Uc(UC_ARCH_X86,UC_MODE_64);base=0x140000000
 for page in [0x300000,0x600000,base+0x4b00000,base+0x5070000,base+0x5290000]:u.mem_map(page,0x10000)
 u.mem_write(base+0x4b0aed6,tooltip_read)
 for rv in [0x5297a60,0x5070ad0,0x5070b70,0x5070be0,0x5070c50,0x5070cc0]:u.mem_write(base+rv,b"\xc3")
 slot_data=0x309e00;slot_choice=slot_data+0x518
 u.mem_write(slot_choice,struct.pack("<II",0x31415926,stored))
 # Other copies can be correct while the tooltip's field is stale.
 u.mem_write(0x3085fa,struct.pack("<H",other));u.mem_write(0x309280,struct.pack("<II",0x12345678,other))
 u.reg_write(UC_X86_REG_RSP,0x608000);u.reg_write(UC_X86_REG_RBP,0x606000)
 u.reg_write(UC_X86_REG_R13,slot_data);u.reg_write(UC_X86_REG_RSI,0)
 u.mem_write(0x608060,b"\x01")
 reads=[]
 def native_reader(uc,at,size,data):
  if at==base+0x5297a60:uc.reg_write(UC_X86_REG_RAX,1)
  elif base+0x5070000<=at<base+0x5080000:
   assert uc.reg_read(UC_X86_REG_RCX)==slot_choice
   assert uc.reg_read(UC_X86_REG_RDX)==slot_choice+4
   value=bytes(uc.mem_read(slot_choice+4,4));uc.mem_write(uc.reg_read(UC_X86_REG_R8),value);reads.append(stored)
 u.hook_add(UC_HOOK_CODE,native_reader)
 u.emu_start(base+0x4b0aed6,base+0x4b0af60,count=100)
 assert struct.unpack("<I",u.mem_read(0x606728,4))[0]==stored
 assert reads==[stored]
print("PASS actual pinned tooltip reader: 8 cases; stale avatar table remains wrong despite correct instance/CreateData, synchronized table reads authoritative choice")
