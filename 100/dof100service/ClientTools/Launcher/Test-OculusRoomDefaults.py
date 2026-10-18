"""Verify the generated N1770 completion hook without attaching to a game.

The native rebuild callee is a bounded ABI fixture, not an emulation of the
complete maze/resource implementation. Original CF950 behavior is documented
separately in Docs/Protocols/Oculus.md.
"""
from pathlib import Path
import re,struct,unittest
from unicorn import Uc,UC_ARCH_X86,UC_MODE_64,UC_HOOK_CODE,UC_HOOK_MEM_READ
from unicorn.x86_const import UC_X86_REG_RAX,UC_X86_REG_RBX,UC_X86_REG_RCX,UC_X86_REG_RDX,UC_X86_REG_RSP,UC_X86_REG_RBP,UC_X86_REG_RSI,UC_X86_REG_RDI,UC_X86_REG_R12,UC_X86_REG_R13,UC_X86_REG_R14,UC_X86_REG_R15

ROOT=Path(__file__).resolve().parent
CODE,STACK,ACTIVE,RETURN,WIRE=0x100000,0x200000,0x300000,0x400000,0x500000
NONVOLATILE=(UC_X86_REG_RBX,UC_X86_REG_RBP,UC_X86_REG_RSI,UC_X86_REG_RDI,UC_X86_REG_R12,UC_X86_REG_R13,UC_X86_REG_R14,UC_X86_REG_R15)

def generated():
    text=(ROOT/'Stubs.cs').read_text(encoding='utf-8-sig')
    return bytes.fromhex(re.search(r'const string OculusRoomDefaults="([0-9A-F]+)"',text)[1])

class OculusRoomDefaultsTests(unittest.TestCase):
    def test_site_preserves_the_original_cookie_check(self):
        text=(ROOT/'SceneCompatSites.cs').read_text(encoding='utf-8-sig')
        sites=re.findall(r'\(0x([0-9A-F]+),"([0-9A-F]+)",Stubs.OculusRoomDefaults,0x([0-9A-F]+)\)',text)
        self.assertEqual(sites,[('25CAD76','E82504D203','62EB1A0')])
        self.assertLessEqual(len(generated()),0x100)

    def test_only_active_running_guide_or_single_rebuilds_after_cookie(self):
        for base in (0x140000000,0x180000000):
            for active in ('null','other','oculus'):
                for state in (0,1,2,3,5):
                    for mode in (0,1,2,3,6):
                        with self.subTest(base=hex(base),active=active,state=state,mode=mode):
                            self.run_vector(base,active,state,mode)

    def run_vector(self,base,active,state,mode):
        uc=Uc(UC_ARCH_X86,UC_MODE_64);mapped=set()
        def page(address):
            start=address&~4095
            if start not in mapped:uc.mem_map(start,4096);mapped.add(start)
        cookie=base+0x62EB1A0;rebuild=base+0x25CF950;manager=base+0xA20AC30
        for address in (CODE,STACK,ACTIVE,RETURN,WIRE,cookie,rebuild,base+0xA236BF0,manager,manager+0x3B4):page(address)
        code=generated().replace(struct.pack('<Q',0x1111111111111111),struct.pack('<Q',cookie))
        self.assertNotIn(struct.pack('<Q',0x1111111111111111),code)
        uc.mem_write(CODE,code);uc.mem_write(cookie,b'\xC3');uc.mem_write(rebuild,b'\xC3')
        uc.mem_write(base+0xA236BF0,struct.pack('<Q',0 if active=='null' else ACTIVE))
        uc.mem_write(ACTIVE,struct.pack('<Q',base+(0x7A3C458 if active=='oculus' else 0x7A3C628)))
        uc.mem_write(manager+0x3B0,struct.pack('<II',mode,state));before=bytes(uc.mem_read(manager,0x3B8))
        uc.mem_write(WIRE,b'\xA5'*360)
        sp=STACK+0x808;uc.mem_write(sp,struct.pack('<Q',RETURN));uc.reg_write(UC_X86_REG_RSP,sp)
        uc.reg_write(UC_X86_REG_RAX,0x123456789ABCDEF0);uc.reg_write(UC_X86_REG_RCX,0xCAFE1234)
        for i,reg in enumerate(NONVOLATILE):uc.reg_write(reg,0xABC00000+i)
        calls=[];reads=[]
        def at_call(_uc,address,size,_):
            if address not in (cookie,rebuild):return
            current=uc.reg_read(UC_X86_REG_RSP)
            self.assertEqual(current&15,8)
            # Verify that each native call owns valid Win64 shadow space.
            uc.mem_write(current+8,b'\xCC'*32)
            if address==cookie:
                self.assertEqual(calls,[]);self.assertEqual(uc.reg_read(UC_X86_REG_RCX),0xCAFE1234);calls.append('cookie')
            else:
                self.assertEqual(calls,['cookie']);self.assertEqual(uc.reg_read(UC_X86_REG_RCX),manager)
                self.assertEqual(uc.reg_read(UC_X86_REG_RDX),0);calls.append('rebuild')
        uc.hook_add(UC_HOOK_CODE,at_call)
        uc.hook_add(UC_HOOK_MEM_READ,lambda _u,_a,address,size,_v,_d:reads.append((address,size)))
        uc.emu_start(CODE,RETURN,count=100)
        expected=['cookie','rebuild'] if active=='oculus' and state==2 and mode in (2,6) else ['cookie']
        self.assertEqual(calls,expected);self.assertEqual(uc.reg_read(UC_X86_REG_RSP),sp+8)
        self.assertEqual(uc.reg_read(UC_X86_REG_RAX),0x123456789ABCDEF0)
        for i,reg in enumerate(NONVOLATILE):self.assertEqual(uc.reg_read(reg),0xABC00000+i)
        self.assertEqual(bytes(uc.mem_read(manager,0x3B8)),before)
        self.assertFalse(any(address<WIRE+360 and address+size>WIRE for address,size in reads))
        self.assertEqual(bytes(uc.mem_read(WIRE,360)),b'\xA5'*360)

if __name__=='__main__':unittest.main()
