"""Execute the generated ACK71 wrapper with bounded native ABI fixtures.

The original card assignment and widget methods are fixtures; this does not
emulate the complete result window or claim that game UI has been observed.
"""
from pathlib import Path
import re,struct,unittest
from unicorn import Uc,UC_ARCH_X86,UC_MODE_64,UC_HOOK_CODE,UC_HOOK_MEM_READ
from unicorn.x86_const import *

ROOT=Path(__file__).resolve().parent
CODE,STACK,ACTIVE,CARD,BUTTON,VTABLE,DONE,WIRE=range(0x100000,0x900000,0x100000)
NONVOLATILE=(UC_X86_REG_RBX,UC_X86_REG_RBP,UC_X86_REG_RSI,UC_X86_REG_RDI,UC_X86_REG_R12,UC_X86_REG_R13,UC_X86_REG_R14,UC_X86_REG_R15)

def generated():
    text=(ROOT/'Stubs.cs').read_text(encoding='utf-8-sig')
    return bytes.fromhex(re.search(r'const string OculusClaimReturn="([0-9A-F]+)"',text)[1])

class OculusClaimReturnTests(unittest.TestCase):
    def test_site_keeps_the_original_free_card_assignment(self):
        text=(ROOT/'SceneCompatSites.cs').read_text(encoding='utf-8-sig')
        self.assertEqual(re.findall(r'\(0x([0-9A-F]+),"([0-9A-F]+)",Stubs.OculusClaimReturn,0x([0-9A-F]+)\)',text),
            [('337D3A4','E8E7A39C01','4D47790')])
        self.assertLessEqual(len(generated()),0x100)

    def test_assignment_precedes_only_the_completed_solo_self_control(self):
        baseline=dict(active='oculus',state=3,mode=2,member=0,owner=0,phase=10,button=True)
        variants=[baseline,baseline|dict(mode=6)]
        for field,values in dict(active=['null','other'],state=[0,1,2,4,5],mode=[0,1,3],
            member=[1,7],owner=[1,255],phase=[0,9,11],button=[False]).items():
            variants.extend(baseline|{field:value} for value in values)
        for base in (0x140000000,0x180000000):
            for vector in variants:
                with self.subTest(base=hex(base),**vector):self.run_vector(base,**vector)

    def run_vector(self,base,active,state,mode,member,owner,phase,button):
        uc=Uc(UC_ARCH_X86,UC_MODE_64);pages=set()
        def page(address):
            start=address&~4095
            if start not in pages:uc.mem_map(start,4096);pages.add(start)
        original=base+0x4D47790;visible=base+0x507D000;enabled=base+0x507D100;manager=base+0xA20AC30
        for address in (CODE,STACK,ACTIVE,CARD,CARD+0x1218,BUTTON,VTABLE,DONE,WIRE,original,visible,enabled,manager,manager+0x3B4,base+0xA236BF0):page(address)
        code=generated().replace(struct.pack('<Q',0x1111111111111111),struct.pack('<Q',original))
        self.assertNotIn(struct.pack('<Q',0x1111111111111111),code);uc.mem_write(CODE,code)
        for address in (original,visible,enabled):uc.mem_write(address,b'\xC3')
        uc.mem_write(base+0xA236BF0,struct.pack('<Q',0 if active=='null' else ACTIVE))
        uc.mem_write(ACTIVE,struct.pack('<Q',base+(0x7A3C458 if active=='oculus' else 0x7A3C628)))
        uc.mem_write(manager+0x3B0,struct.pack('<II',mode,state));before=bytes(uc.mem_read(manager,0x3B8))
        uc.mem_write(CARD+0xC,struct.pack('<I',phase));uc.mem_write(CARD+0x1218,struct.pack('<Q',BUTTON if button else 0))
        uc.mem_write(BUTTON,struct.pack('<Q',VTABLE));uc.mem_write(VTABLE+0x10,struct.pack('<QQ',visible,enabled))
        uc.mem_write(WIRE,b'\xA5'*33);sp=STACK+0x808;uc.mem_write(sp,struct.pack('<Q',DONE))
        uc.reg_write(UC_X86_REG_RSP,sp);uc.reg_write(UC_X86_REG_RCX,CARD);uc.reg_write(UC_X86_REG_RDX,member);uc.reg_write(UC_X86_REG_R8,owner)
        for i,reg in enumerate(NONVOLATILE):uc.reg_write(reg,0xABC00000+i)
        calls=[];reads=[]
        def call(_u,address,_size,_data):
            if address not in (original,visible,enabled):return
            rsp=uc.reg_read(UC_X86_REG_RSP);self.assertEqual(rsp&15,8);uc.mem_write(rsp+8,b'\xCC'*32)
            if address==original:
                self.assertEqual(calls,[]);self.assertEqual(uc.reg_read(UC_X86_REG_RCX),CARD)
                self.assertEqual(uc.reg_read(UC_X86_REG_RDX),member);self.assertEqual(uc.reg_read(UC_X86_REG_R8),owner)
                uc.reg_write(UC_X86_REG_RAX,0x12345678);calls.append('assignment')
            else:
                self.assertEqual(uc.reg_read(UC_X86_REG_RCX),BUTTON);self.assertEqual(uc.reg_read(UC_X86_REG_RDX),1)
                calls.append('visible' if address==visible else 'enabled');uc.reg_write(UC_X86_REG_RAX,0xDEAD)
        uc.hook_add(UC_HOOK_CODE,call)
        uc.hook_add(UC_HOOK_MEM_READ,lambda _u,_a,address,size,_v,_d:reads.append((address,size)))
        uc.emu_start(CODE,DONE,count=160)
        allowed=active=='oculus' and state==3 and mode in (2,6) and member==owner==0 and phase==10 and button
        self.assertEqual(calls,['assignment','visible','enabled'] if allowed else ['assignment'])
        self.assertEqual(uc.reg_read(UC_X86_REG_RAX),0x12345678);self.assertEqual(uc.reg_read(UC_X86_REG_RSP),sp+8)
        for i,reg in enumerate(NONVOLATILE):self.assertEqual(uc.reg_read(reg),0xABC00000+i)
        self.assertEqual(bytes(uc.mem_read(manager,0x3B8)),before)
        self.assertFalse(any(address<WIRE+33 and address+size>WIRE for address,size in reads))
        self.assertEqual(bytes(uc.mem_read(WIRE,33)),b'\xA5'*33)

if __name__=='__main__':unittest.main()
