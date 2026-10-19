"""Execute the card-event tail with bounded ABI fixtures, not a complete UI.
Uses observed remapped free slot and tests later native hiding before each event.
"""
from pathlib import Path
import re,struct,unittest
from unicorn import Uc,UC_ARCH_X86,UC_MODE_64,UC_HOOK_CODE,UC_HOOK_MEM_READ
from unicorn.x86_const import *
ROOT=Path(__file__).resolve().parent
CODE,STACK,ACTIVE,CARD,BUTTON,VTABLE,DONE,WIRE=range(0x100000,0x900000,0x100000)
NONVOLATILE=(UC_X86_REG_RBX,UC_X86_REG_RBP,UC_X86_REG_RSI,UC_X86_REG_RDI,UC_X86_REG_R12,UC_X86_REG_R13,UC_X86_REG_R14,UC_X86_REG_R15)
def generated():
    return bytes.fromhex(re.search(r'const string OculusClaimReturn="([0-9A-F]+)"',(ROOT/'Stubs.cs').read_text(encoding='utf-8-sig'))[1])
class OculusClaimReturnTests(unittest.TestCase):
    def test_four_native_controls_keep_only_disabled_retry_and_enabled_town(self):
        for mode in (2,6):
            uc=Uc(UC_ARCH_X86,UC_MODE_64);base=0x140000000;pages=set()
            original=base+0x62EB1A0;show=base+0x50B4720;enable=base+0x507E9C0;place=base+0x507EB10;manager=base+0xA20AC30
            for address in (CODE,STACK,ACTIVE,CARD,CARD+0xF70,CARD+0x1238,BUTTON,VTABLE,DONE,original,show,enable,place,manager,base+0xA236BF0):
                page=address&~4095
                if page not in pages:uc.mem_map(page,4096);pages.add(page)
            uc.mem_write(CODE,generated().replace(struct.pack('<Q',0x1111111111111111),struct.pack('<Q',original)))
            for address in (original,show,enable,place):uc.mem_write(address,b'\xC3')
            uc.mem_write(base+0xA236BF0,struct.pack('<Q',ACTIVE));uc.mem_write(ACTIVE,struct.pack('<Q',base+0x7A3C458))
            uc.mem_write(manager+0x3B0,struct.pack('<II',mode,3));uc.mem_write(CARD+0xC,struct.pack('<I',10));uc.mem_write(CARD+0xF70,struct.pack('<8i',-1,0,-1,-1,-1,-1,-1,-1))
            uc.mem_write(VTABLE+0x10,struct.pack('<QQ',show,enable))
            # The failed version's selector is already visible at the first
            # native layout position. The actual town control starts hidden.
            picker=BUTTON+0x900
            uc.mem_write(CARD+0x1398,struct.pack('<Q',picker));uc.mem_write(picker,struct.pack('<Q',VTABLE))
            uc.mem_write(picker+0x88,b'\x01\x01')
            for index in range(4):
                pointer=BUTTON+0x200*index;uc.mem_write(CARD+0x1208+16*index,struct.pack('<Q',pointer));uc.mem_write(pointer,struct.pack('<Q',VTABLE))
                uc.mem_write(pointer+0x88,bytes([index==1,1]));uc.mem_write(pointer+0x8C,struct.pack('<ii',540,76))
            calls=[]
            def call(_u,address,_size,_data):
                if address not in (original,show,enable,place):return
                pointer=uc.reg_read(UC_X86_REG_RCX)
                if address==original:return
                self.assertIn(pointer,[BUTTON+0x200*i for i in range(4)]+[picker])
                if pointer==picker:self.assertNotEqual(address,place)
                if address==place:uc.mem_write(pointer+0x8C,struct.pack('<ii',uc.reg_read(UC_X86_REG_RDX),uc.reg_read(UC_X86_REG_R8)))
                else:uc.mem_write(pointer+(0x88 if address==show else 0x89),bytes([uc.reg_read(UC_X86_REG_RDX)]))
                calls.append(address)
            uc.hook_add(UC_HOOK_CODE,call);sp=STACK+0x808;uc.reg_write(UC_X86_REG_R14,CARD)
            for cycle in range(2):
                calls.clear();uc.mem_write(sp,struct.pack('<Q',DONE));uc.reg_write(UC_X86_REG_RSP,sp);uc.emu_start(CODE,DONE,count=1500)
                self.assertEqual([bytes(uc.mem_read(BUTTON+0x200*i+0x88,2)) for i in range(4)],[b'\x01\x00',b'\x00\x01',b'\x01\x01',b'\x00\x01'])
                self.assertEqual(struct.unpack('<ii',bytes(uc.mem_read(BUTTON+0x8C,8))),(540,76))
                self.assertEqual(struct.unpack('<ii',bytes(uc.mem_read(BUTTON+0x400+0x8C,8))),(540,106))
                self.assertEqual(bytes(uc.mem_read(picker+0x88,2)),b'\x00\x00')
                if cycle==1:self.assertEqual(calls,[])
    def test_site_retains_event_cookie_and_leaves_ack71_native(self):
        text=(ROOT/'SceneCompatSites.cs').read_text(encoding='utf-8-sig')
        self.assertEqual(re.findall(r'\(0x([0-9A-F]+),"([0-9A-F]+)",Stubs.OculusClaimReturn,0x([0-9A-F]+)\)',text),[('4D3302A','E871815B01','62EB1A0')])
        self.assertNotIn('(0x337D3A4,',text);self.assertLessEqual(len(generated()),0x200)
    def test_native_hidden_controls_and_remapped_free_slot_restore_after_event(self):
        baseline=dict(active='oculus',state=3,mode=2,phase=10,slot=1,owner=0,button=True,visible=0,enabled=1,position=(0,0))
        variants=[baseline,baseline|dict(mode=6),baseline|dict(slot=0),baseline|dict(slot=7),baseline|dict(visible=1,enabled=0),baseline|dict(enabled=0),baseline|dict(visible=1),baseline|dict(position=(540,106)),baseline|dict(position=(0,106))]
        for field,values in dict(active=['null','other'],state=[0,1,2,4,5],mode=[0,1,3],phase=[0,8,9,11],slot=[-1],owner=[1,7,255],button=[False]).items():
            variants.extend(baseline|{field:value} for value in values)
        for base in (0x140000000,0x180000000):
            for vector in variants:
                with self.subTest(base=hex(base),**vector):self.run_vector(base,**vector)
    def run_vector(self,base,active,state,mode,phase,slot,owner,button,visible,enabled,position):
        uc=Uc(UC_ARCH_X86,UC_MODE_64);pages=set()
        def page(address):
            start=address&~4095
            if start not in pages:uc.mem_map(start,4096);pages.add(start)
        original=base+0x62EB1A0;show=base+0x50B4720;enable=base+0x507E9C0;place=base+0x507EB10;manager=base+0xA20AC30
        for address in (CODE,STACK,ACTIVE,CARD,CARD+0xF70,CARD+0x1228,BUTTON,VTABLE,DONE,WIRE,original,show,enable,place,manager,manager+0x3B4,base+0xA236BF0):page(address)
        code=generated().replace(struct.pack('<Q',0x1111111111111111),struct.pack('<Q',original));uc.mem_write(CODE,code)
        self.assertNotIn(struct.pack('<Q',0x1111111111111111),code)
        for address in (original,show,enable,place):uc.mem_write(address,b'\xC3')
        uc.mem_write(base+0xA236BF0,struct.pack('<Q',0 if active=='null' else ACTIVE));uc.mem_write(ACTIVE,struct.pack('<Q',base+(0x7A3C458 if active=='oculus' else 0x7A3C628)))
        uc.mem_write(manager+0x3B0,struct.pack('<II',mode,state));before=bytes(uc.mem_read(manager,0x3B8))
        uc.mem_write(CARD+0xC,struct.pack('<I',phase));uc.mem_write(CARD+0x1228,struct.pack('<Q',BUTTON if button else 0))
        picker=BUTTON+0x400
        uc.mem_write(CARD+0x1398,struct.pack('<Q',picker));uc.mem_write(picker,struct.pack('<Q',VTABLE))
        assignments=[-1]*8
        if slot>=0:assignments[slot]=owner
        owners=struct.pack('<8i',*assignments);uc.mem_write(CARD+0xF70,owners)
        uc.mem_write(BUTTON,struct.pack('<Q',VTABLE));uc.mem_write(VTABLE+0x10,struct.pack('<QQ',show,enable));uc.mem_write(WIRE,b'\xA5'*33)
        uc.mem_write(BUTTON+0x8C,struct.pack('<ii',*position))
        sp=STACK+0x808;cookie=0x1234432112344321;original_xmm=0x8877665544332211FFEEDDCCBBAA0099;calls=[];reads=[]
        for i,reg in enumerate(NONVOLATILE):uc.reg_write(reg,CARD if reg==UC_X86_REG_R14 else 0xABC00000+i)
        def call(_u,address,_size,_data):
            if address not in (original,show,enable,place):return
            rsp=uc.reg_read(UC_X86_REG_RSP);self.assertEqual(rsp&15,8);uc.mem_write(rsp+8,b'\xCC'*32)
            if address==original:
                self.assertEqual(uc.reg_read(UC_X86_REG_RCX),cookie);uc.reg_write(UC_X86_REG_RAX,0x12345678);uc.reg_write(UC_X86_REG_XMM0,original_xmm);calls.append('cookie')
            elif address==place:
                self.assertEqual(uc.reg_read(UC_X86_REG_RCX),BUTTON)
                self.assertEqual((uc.reg_read(UC_X86_REG_RDX),uc.reg_read(UC_X86_REG_R8)),(540,106))
                calls.append('position');uc.mem_write(BUTTON+0x8C,struct.pack('<ii',540,106));uc.reg_write(UC_X86_REG_RAX,0xDEAD);uc.reg_write(UC_X86_REG_XMM0,0xDEAD)
            else:
                pointer=uc.reg_read(UC_X86_REG_RCX);self.assertIn(pointer,(BUTTON,picker))
                self.assertEqual(uc.reg_read(UC_X86_REG_RDX),0 if pointer==picker else 1)
                calls.append(('picker-' if pointer==picker else '')+('visible' if address==show else 'enabled'))
                uc.mem_write(pointer+(0x88 if address==show else 0x89),b'\x00' if pointer==picker else b'\x01');uc.reg_write(UC_X86_REG_RAX,0xDEAD);uc.reg_write(UC_X86_REG_XMM0,0xDEAD)
        uc.hook_add(UC_HOOK_CODE,call);uc.hook_add(UC_HOOK_MEM_READ,lambda _u,_a,address,size,_v,_d:reads.append((address,size)))
        allowed=active=='oculus' and state==3 and mode in (2,6) and phase==10 and slot>=0 and owner==0 and button
        for cycle in range(3):
            if cycle<2:
                uc.mem_write(BUTTON+0x88,bytes([visible,enabled]));uc.mem_write(picker+0x88,b'\x01\x01')
            calls.clear();uc.mem_write(sp,struct.pack('<Q',DONE));uc.reg_write(UC_X86_REG_RSP,sp);uc.reg_write(UC_X86_REG_RCX,cookie);uc.emu_start(CODE,DONE,count=1500)
            expected=['cookie']
            if allowed and cycle<2:
                if not visible:expected.append('visible')
                if not enabled:expected.append('enabled')
            if allowed and cycle==0 and position!=(540,106):expected.append('position')
            if allowed and cycle<2:expected.extend(['picker-visible','picker-enabled'])
            self.assertEqual(calls,expected);self.assertEqual(uc.reg_read(UC_X86_REG_RAX),0x12345678);self.assertEqual(uc.reg_read(UC_X86_REG_XMM0),original_xmm);self.assertEqual(uc.reg_read(UC_X86_REG_RSP),sp+8)
            for i,reg in enumerate(NONVOLATILE):self.assertEqual(uc.reg_read(reg),CARD if reg==UC_X86_REG_R14 else 0xABC00000+i)
            if allowed:self.assertEqual(bytes(uc.mem_read(BUTTON+0x88,2)),b'\x01\x01')
            self.assertEqual(bytes(uc.mem_read(picker+0x88,2)),b'\x00\x00' if allowed else b'\x01\x01')
            self.assertEqual(struct.unpack('<ii',bytes(uc.mem_read(BUTTON+0x8C,8))),(540,106) if allowed and position!=(540,106) else position)
        self.assertEqual(bytes(uc.mem_read(CARD+0xF70,32)),owners);self.assertEqual(bytes(uc.mem_read(manager,0x3B8)),before)
        self.assertFalse(any(address<WIRE+33 and address+size>WIRE for address,size in reads));self.assertEqual(bytes(uc.mem_read(WIRE,33)),b'\xA5'*33)
if __name__=='__main__':unittest.main()
