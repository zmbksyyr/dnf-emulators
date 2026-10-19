"""Run the generated self-only HUD bridge with independent native ABI fixtures."""
import re, struct, unittest
from pathlib import Path
from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE, UC_HOOK_MEM_WRITE
from unicorn.x86_const import *

TEXT=Path(__file__).with_name('PartyVitalsStub.cs').read_text(encoding='utf-8-sig')
CODE_BYTES=bytes.fromhex(re.search(r'Code="([0-9A-F]+)"',TEXT)[1])
CODE,STACK,OUTER,ACTOR,TABLE,DONE=range(0x100000,0x700000,0x100000)
VOL=(UC_X86_REG_RAX,UC_X86_REG_RCX,UC_X86_REG_RDX,UC_X86_REG_R8,UC_X86_REG_R9,UC_X86_REG_R10,UC_X86_REG_R11)
NONVOL=(UC_X86_REG_RBP,UC_X86_REG_RSI,UC_X86_REG_R12,UC_X86_REG_R13,UC_X86_REG_R14,UC_X86_REG_R15)

class PartyVitalsTests(unittest.TestCase):
    def run_bridge(self,base=0x140000000,local='fallback',hp=100,maximum=100,mp=100,mpmax=100,bad_slot=None,cache=0):
        uc=Uc(UC_ARCH_X86,UC_MODE_64);pages=set();calls=[];writes=[]
        def map_at(a,size=4096):
            for page in range(a&~4095,(a+size+4095)&~4095,4096):
                if page not in pages:uc.mem_map(page,4096);pages.add(page)
        for a,size in [(CODE,4096),(STACK,16384),(OUTER,8192),(ACTOR,4096),(TABLE,4096),(DONE,4096),(base+0xA4E3000,8192)]:map_at(a,size)
        offsets={0x3C762C0:hp,0x3C76390:maximum,0x3C778E0:mp,0x3C77970:mpmax}
        for rva in [*offsets,0x5079770,0x5079720,0x3F83DB0]:map_at(base+rva)
        def q(a,v):uc.mem_write(a,struct.pack('<Q',v))
        q(OUTER+0x6D0,0 if local=='missing' else ACTOR);q(ACTOR,TABLE)
        q(base+0xA4E3D10,ACTOR if local=='primary' else 0)
        q(base+0xA4E3CC0,ACTOR if local=='fallback' else 0)
        for slot,rva in [(0xA20,0x3C762C0),(0xA28,0x3C76390),(0xA30,0x3C778E0),(0xA38,0x3C77970)]:q(TABLE+slot,base+rva+(1 if slot==bad_slot else 0))
        uc.mem_write(OUTER+0x48C,struct.pack('<I',cache))
        code=CODE_BYTES.replace(struct.pack('<Q',0x1111111111111111),struct.pack('<Q',base)).replace(struct.pack('<Q',0x2222222222222222),struct.pack('<Q',DONE))
        uc.mem_write(CODE,code);sp=STACK+0x3000;uc.reg_write(UC_X86_REG_RSP,sp)
        for i,reg in enumerate(NONVOL):uc.reg_write(reg,OUTER if reg==UC_X86_REG_R15 else 0x123000+i)
        for i in range(16):uc.reg_write(UC_X86_REG_XMM0+i,0x456000+i)
        def native(_uc,address,_size,_data):
            rva=address-base
            if rva not in [*offsets,0x5079770,0x5079720,0x3F83DB0]:return
            calls.append(rva);at=uc.reg_read(UC_X86_REG_RSP);self.assertEqual(at&15,8)
            uc.mem_write(at+8,b'\xCA'*32)
            if rva in offsets:
                self.assertEqual(uc.reg_read(UC_X86_REG_RCX),ACTOR);result=offsets[rva]
            elif rva==0x3F83DB0:
                self.assertEqual(uc.reg_read(UC_X86_REG_RCX),OUTER);result=OUTER+0x50
            else:
                self.assertEqual(uc.reg_read(UC_X86_REG_RCX),0);self.assertEqual(uc.reg_read(UC_X86_REG_RDX),100)
                current,limit=(hp,maximum) if rva==0x5079770 else (mp,mpmax)
                self.assertEqual(uc.reg_read(UC_X86_REG_R8),current);self.assertEqual(uc.reg_read(UC_X86_REG_R9),limit)
                result=100 if current>=limit else 0 if current<=0 else current*100//limit
            for i,reg in enumerate(VOL):uc.reg_write(reg,0xA000+i)
            for i in range(6):uc.reg_write(UC_X86_REG_XMM0+i,0xB000+i)
            uc.reg_write(UC_X86_REG_RAX,result);uc.reg_write(UC_X86_REG_RIP,struct.unpack('<Q',uc.mem_read(at,8))[0]);uc.reg_write(UC_X86_REG_RSP,at+8)
        uc.hook_add(UC_HOOK_CODE,native)
        uc.hook_add(UC_HOOK_MEM_WRITE,lambda _u,_a,a,s,_v,_d:writes.append((a,s)))
        uc.emu_start(CODE,DONE,count=1000)
        self.assertEqual(uc.reg_read(UC_X86_REG_RSP),sp)
        for i,reg in enumerate(NONVOL):self.assertEqual(uc.reg_read(reg),OUTER if reg==UC_X86_REG_R15 else 0x123000+i)
        for i in range(6,16):self.assertEqual(uc.reg_read(UC_X86_REG_XMM0+i),0x456000+i)
        self.assertTrue(all(STACK<=a and a+s<=STACK+16384 for a,s in writes))
        return uc.reg_read(UC_X86_REG_RBX),uc.reg_read(UC_X86_REG_RDI),calls

    def test_local_separate_ratios_and_native_64_bit_hp(self):
        for base in (0x140000000,0x180000000):
            for local in ('primary','fallback'):
                for values,expected in [((100,100,100,100),(100,100)),((25,100,70,100),(25,70)),((0,100,30,100),(0,30)),((5_000_000_000,10_000_000_000,7,10),(50,70)),((120,100,0,100),(100,0))]:
                    with self.subTest(base=base,local=local,values=values):
                        hp,mp,calls=self.run_bridge(base,local,*values);self.assertEqual((hp,mp),expected);self.assertEqual(len(calls),6)
    def test_remote_missing_and_unknown_getters_keep_native_cache(self):
        for local,bad in [('remote',None),('missing',None),*[( 'primary',slot) for slot in (0xA20,0xA28,0xA30,0xA38)]]:
            with self.subTest(local=local,bad=bad):
                hp,mp,calls=self.run_bridge(local=local,bad_slot=bad,cache=37);self.assertEqual((hp,mp),(37,37));self.assertEqual(calls,[0x3F83DB0])

if __name__=='__main__':unittest.main()
