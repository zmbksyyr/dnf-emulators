"""Execute the two local guard wrappers; native UI acceptance is separate."""
from pathlib import Path
import re, struct, unittest
from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE, UC_HOOK_MEM_WRITE
from unicorn.x86_const import *

ROOT=Path(__file__).resolve().parent
CODE, STACK, ACTIVE, CARD, GAME, DUNGEON, DONE=range(0x100000,0x800000,0x100000)
NONVOLATILE=(UC_X86_REG_RBX,UC_X86_REG_RBP,UC_X86_REG_RSI,UC_X86_REG_RDI,UC_X86_REG_R12,UC_X86_REG_R13,UC_X86_REG_R14,UC_X86_REG_R15)

def generated():
    return bytes.fromhex(re.search(r'const string OculusClaimInput="([0-9A-F]+)"',(ROOT/'Stubs.cs').read_text())[1])

class OculusClaimInputTests(unittest.TestCase):
    def test_only_the_two_result_guard_calls_are_replaced(self):
        text=(ROOT/'SceneCompatSites.cs').read_text()
        sites=re.findall(r'\(0x([0-9A-F]+),"([0-9A-F]+)",Stubs.OculusClaimInput,0x([0-9A-F]+)\)',text)
        self.assertEqual(sites,[('4D32DE1','E84AD60000','4D40430'),('4D41FC3','E868E4FFFF','4D40430')])
        self.assertNotIn('(0x4D40430,',text)
        self.assertLessEqual(len(generated()),0x200)

    def test_claimed_solo_type96_exclusion_and_abi(self):
        baseline=dict(active='oculus',state=3,mode=2,phase=10,owner=0,slot=1,game=True,dungeon=True,kind=96,blocked=True)
        vectors=[baseline,baseline|dict(mode=6),baseline|dict(slot=0),baseline|dict(slot=7)]
        for name,values in dict(active=['null','other'],state=[0,1,2,4],mode=[0,1,3],phase=[8,9,11],owner=[-1,1,7],game=[False],dungeon=[False],kind=[0,120,121],blocked=[False]).items():
            vectors.extend(baseline|{name:value} for value in values)
        for base in (0x140000000,0x180000000):
            for vector in vectors:
                with self.subTest(base=hex(base),**vector):self.run_vector(base,**vector)

    def run_vector(self,base,active,state,mode,phase,owner,slot,game,dungeon,kind,blocked):
        uc=Uc(UC_ARCH_X86,UC_MODE_64);pages=set()
        original=base+0x4D40430;getter=base+0x3A4BE40;manager=base+0xA20AC30
        for a in (CODE,STACK,ACTIVE,CARD,CARD+0xF70,GAME,DUNGEON,DUNGEON+0xB84,DONE,original,getter,manager,base+0xA236BF0):
            page=a&~4095
            if page not in pages:uc.mem_map(page,4096);pages.add(page)
        uc.mem_write(CODE,generated().replace(struct.pack('<Q',0x1111111111111111),struct.pack('<Q',original)))
        uc.mem_write(original,b'\xC3');uc.mem_write(getter,b'\xC3')
        uc.mem_write(base+0xA236BF0,struct.pack('<Q',0 if active=='null' else ACTIVE))
        uc.mem_write(ACTIVE,struct.pack('<Q',base+(0x7A3C458 if active=='oculus' else 0x7A3C628)))
        uc.mem_write(manager+0x3B0,struct.pack('<II',mode,state));uc.mem_write(CARD+0xC,struct.pack('<I',phase))
        owners=[-1]*8;owners[slot]=owner;uc.mem_write(CARD+0xF70,struct.pack('<8i',*owners))
        uc.mem_write(base+0xA236B48,struct.pack('<Q',GAME if game else 0));uc.mem_write(DUNGEON+0xB84,struct.pack('<I',kind))
        sp=STACK+0x808;uc.mem_write(sp,struct.pack('<Q',DONE));uc.reg_write(UC_X86_REG_RSP,sp);uc.reg_write(UC_X86_REG_RCX,CARD)
        for i,reg in enumerate(NONVOLATILE):uc.reg_write(reg,0xABC00000+i)
        original_rax=0x123456789ABCDE00|int(blocked);original_xmm=0x8877665544332211FFEEDDCCBBAA0099;calls=[];writes=[]
        def call(_uc,address,_size,_data):
            if address not in (original,getter):return
            rsp=uc.reg_read(UC_X86_REG_RSP);self.assertEqual(rsp&15,8);uc.mem_write(rsp+8,b'\xCC'*32)
            self.assertEqual(uc.reg_read(UC_X86_REG_RCX),CARD if address==original else GAME)
            calls.append(address)
            for reg in (UC_X86_REG_RCX,UC_X86_REG_RDX,UC_X86_REG_R8,UC_X86_REG_R9,UC_X86_REG_R10,UC_X86_REG_R11):uc.reg_write(reg,0xDEAD)
            uc.reg_write(UC_X86_REG_RAX,original_rax if address==original else DUNGEON if dungeon else 0)
            uc.reg_write(UC_X86_REG_XMM0,original_xmm if address==original else 0xDEAD)
        uc.hook_add(UC_HOOK_CODE,call);uc.hook_add(UC_HOOK_MEM_WRITE,lambda _u,_a,address,size,_v,_d:writes.append((address,size)))
        uc.emu_start(CODE,DONE,count=500)
        qualified=active=='oculus' and state==3 and mode in (2,6) and phase==10 and owner==0
        allowed=blocked and qualified and game and dungeon and kind==96
        self.assertEqual(uc.reg_read(UC_X86_REG_RAX),original_rax&~255 if allowed else original_rax)
        self.assertEqual(calls,[original]+([getter] if blocked and qualified and game else []))
        self.assertEqual(uc.reg_read(UC_X86_REG_RSP),sp+8);self.assertEqual(uc.reg_read(UC_X86_REG_XMM0),original_xmm)
        for i,reg in enumerate(NONVOLATILE):self.assertEqual(uc.reg_read(reg),0xABC00000+i)
        self.assertTrue(all(STACK<=a and a+s<=STACK+4096 for a,s in writes))

if __name__=='__main__':unittest.main()
