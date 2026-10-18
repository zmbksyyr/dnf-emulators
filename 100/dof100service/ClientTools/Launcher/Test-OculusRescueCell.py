"""Generated rescue hook ABI/guard checks; native creation is a bounded fixture.

These checks do not emulate the NPC implementation or establish UI acceptance.
"""
from pathlib import Path
import re,struct,unittest
from unicorn import Uc,UC_ARCH_X86,UC_MODE_64,UC_HOOK_CODE,UC_HOOK_MEM_READ
from unicorn.x86_const import *

ROOT=Path(__file__).resolve().parent
CODE,STACK,ACTIVE,RETURN,WIRE,GAME,DUNGEON=0x100000,0x200000,0x300000,0x400000,0x500000,0x600000,0x700000
NONVOL=(UC_X86_REG_RBX,UC_X86_REG_RBP,UC_X86_REG_RSI,UC_X86_REG_RDI,UC_X86_REG_R12,UC_X86_REG_R13,UC_X86_REG_R14,UC_X86_REG_R15)
VOLATILE=(UC_X86_REG_RCX,UC_X86_REG_RDX,UC_X86_REG_R8,UC_X86_REG_R9,UC_X86_REG_R10,UC_X86_REG_R11)
RESULT=0x12345678ABCDEF00

def generated():
    return bytes.fromhex(re.search(r'const string OculusRescueCell="([0-9A-F]+)"',(ROOT/'Stubs.cs').read_text(encoding='utf-8-sig'))[1])

class OculusRescueCellTests(unittest.TestCase):
    def test_site_retains_the_original_five_argument_setter(self):
        source=(ROOT/'SceneCompatSites.cs').read_text(encoding='utf-8-sig')
        self.assertEqual(re.findall(r'\(0x([0-9A-F]+),"([0-9A-F]+)",Stubs.OculusRescueCell,0x([0-9A-F]+)\)',source),[('25CAD46','E875770000','25D24C0')])
        self.assertLessEqual(len(generated()),0x200)
        self.assertLessEqual(len(re.findall(r'\(0x[0-9A-F]+,',source))*0x200,0x10000)

    def test_guard_rejections_still_call_the_original_setter(self):
        cases=[{},dict(active='null'),dict(active='other'),dict(manager=False),dict(game=False),dict(dungeon=False)]
        cases += [dict(phase=value) for value in (0,1,3,5)]
        cases += [dict(mode=value) for value in (0,1,3)]
        cases += [dict(state=value) for value in (0,1,3,6)]
        cases += [dict(current=(2,4)),dict(current=(3,5)),dict(current=(-1,4))]
        for base in (0x140000000,0x180000000):
            for case in cases:
                with self.subTest(base=hex(base),case=case):self.vector(base,**case)

    def test_repeated_full_snapshots_refresh_only_the_current_rescue_cell(self):
        for base in (0x140000000,0x180000000):
            for mode in (2,6):
                for repeat in range(2):
                    for y in range(6):
                        for x in range(10):
                            with self.subTest(base=hex(base),mode=mode,repeat=repeat,x=x,y=y):
                                self.vector(base,mode=mode,xy=(x,y),state=8 if (x,y)==(3,4) else 0)

    def vector(self,base,active='oculus',manager=True,game=True,dungeon=True,phase=2,mode=2,state=8,xy=(3,4),current=(3,4)):
        uc=Uc(UC_ARCH_X86,UC_MODE_64);mapped=set()
        def page(address):
            start=address&~4095
            if start not in mapped:uc.mem_map(start,4096);mapped.add(start)
        mgr=base+0xA20AC30;passed_mgr=mgr if manager else ACTIVE+0x200
        targets=dict(setter=base+0x25D24C0,game=base+0x33795F0,dungeon=base+0x3A4C000,x=base+0x3F1ACA0,y=base+0x3F1ACB0,create=base+0x25D4020)
        for address in (CODE,STACK,ACTIVE,RETURN,WIRE,GAME,DUNGEON,mgr,mgr+0x3B4,base+0xA236BF0,*targets.values()):page(address)
        code=generated().replace(struct.pack('<Q',0x1111111111111111),struct.pack('<Q',targets['setter']))
        self.assertNotIn(struct.pack('<Q',0x1111111111111111),code)
        uc.mem_write(CODE,code)
        for address in targets.values():uc.mem_write(address,b'\xC3')
        uc.mem_write(base+0xA236BF0,struct.pack('<Q',0 if active=='null' else ACTIVE))
        uc.mem_write(ACTIVE,struct.pack('<Q',base+(0x7A3C458 if active=='oculus' else 0x7A3C628)))
        uc.mem_write(mgr+0x3B0,struct.pack('<II',mode,phase));before=bytes(uc.mem_read(mgr,0x3B8))
        uc.mem_write(WIRE,b'\xA5'*360)
        sp=STACK+0x808;uc.mem_write(sp,struct.pack('<Q',RETURN));uc.mem_write(sp+0x28,struct.pack('<I',0x18427432))
        uc.reg_write(UC_X86_REG_RSP,sp)
        for i,reg in enumerate(NONVOL):uc.reg_write(reg,0xABC00000+i)
        uc.reg_write(UC_X86_REG_RCX,passed_mgr);uc.reg_write(UC_X86_REG_RDX,xy[0]);uc.reg_write(UC_X86_REG_R8,xy[1]);uc.reg_write(UC_X86_REG_R9,state)
        calls=[];reads=[]
        def at_call(_uc,address,size,_):
            kind=next((kind for kind,entry in targets.items() if entry==address),None)
            if kind is None:return
            at=uc.reg_read(UC_X86_REG_RSP);self.assertEqual(at&15,8)
            if kind=='setter':
                self.assertEqual(calls,[])
                self.assertEqual([uc.reg_read(reg) for reg in (UC_X86_REG_RCX,UC_X86_REG_RDX,UC_X86_REG_R8,UC_X86_REG_R9)],[passed_mgr,*xy,state])
                self.assertEqual(struct.unpack('<I',bytes(uc.mem_read(at+0x28,4)))[0],0x18427432)
                result=RESULT
            elif kind=='game':result=GAME if game else 0
            elif kind=='dungeon':self.assertEqual(uc.reg_read(UC_X86_REG_RCX),GAME);result=DUNGEON if dungeon else 0
            elif kind in ('x','y'):
                self.assertEqual(uc.reg_read(UC_X86_REG_RCX),DUNGEON);result=current[0 if kind=='x' else 1]&0xFFFFFFFF
            else:
                self.assertEqual(calls,['setter','game','dungeon','x','y'])
                self.assertEqual([uc.reg_read(reg) for reg in (UC_X86_REG_RCX,UC_X86_REG_RDX,UC_X86_REG_R8)],[mgr,0,0]);result=0xBAD
            calls.append(kind)
            uc.mem_write(at+8,b'\xCC'*32)
            for reg in VOLATILE:uc.reg_write(reg,0xC0FFEE00+reg)
            uc.reg_write(UC_X86_REG_RAX,result)
        uc.hook_add(UC_HOOK_CODE,at_call)
        uc.hook_add(UC_HOOK_MEM_READ,lambda _u,_a,address,size,_v,_d:reads.append((address,size)))
        uc.emu_start(CODE,RETURN,count=200)
        expected=['setter']
        allowed=manager and active=='oculus' and phase==2 and mode in (2,6) and state==8
        if allowed:
            expected.append('game')
            if game:
                expected.append('dungeon')
                if dungeon:
                    expected.append('x')
                    if current[0]==xy[0]:
                        expected.append('y')
                        if current[1]==xy[1]:expected.append('create')
        self.assertEqual(calls,expected);self.assertEqual(uc.reg_read(UC_X86_REG_RAX),RESULT);self.assertEqual(uc.reg_read(UC_X86_REG_RSP),sp+8)
        for i,reg in enumerate(NONVOL):self.assertEqual(uc.reg_read(reg),0xABC00000+i)
        self.assertEqual(bytes(uc.mem_read(mgr,0x3B8)),before)
        self.assertFalse(any(address<WIRE+360 and address+size>WIRE for address,size in reads))

if __name__=='__main__':unittest.main()
