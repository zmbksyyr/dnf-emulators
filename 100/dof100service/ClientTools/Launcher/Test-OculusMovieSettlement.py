"""Execute generated Win64 sequencing code, including clobbering native callees."""
import re, struct, unittest
from pathlib import Path
from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE, UC_HOOK_MEM_WRITE
from unicorn.x86_const import *

ROOT=Path(__file__).resolve().parent
CODE,DATA,STACK,SCENE,UI,MOVIE,NAME,TEB,DONE=range(0x100000,0xA00000,0x100000)
VOL=(UC_X86_REG_RAX,UC_X86_REG_RCX,UC_X86_REG_RDX,UC_X86_REG_R8,UC_X86_REG_R9,UC_X86_REG_R10,UC_X86_REG_R11)
NONVOL=(UC_X86_REG_RBX,UC_X86_REG_RBP,UC_X86_REG_RSI,UC_X86_REG_RDI,UC_X86_REG_R12,UC_X86_REG_R13,UC_X86_REG_R14,UC_X86_REG_R15)
TEXT=(ROOT/'OculusMovieSettlementStub.cs').read_text(encoding='utf-8-sig')
CODE_BYTES=bytes.fromhex(re.search(r'Code="([0-9A-F]+)"',TEXT)[1])
OFF={name:int(re.search(r'\b'+name+r' = (\d+)',TEXT)[1]) for name in ('Update','NativeSettle','NativeUpdate')}

class MovieSequencingTests(unittest.TestCase):
    def setup_vm(self,base=0x140000000):
        self.uc=uc=Uc(UC_ARCH_X86,UC_MODE_64);self.calls=[];self.writes=[];self.pages=set();self.base=base
        def map_at(a,size=4096):
            for page in range(a&~4095,(a+size+4095)&~4095,4096):
                if page not in self.pages:uc.mem_map(page,4096);self.pages.add(page)
        for a,size in ((CODE,4096),(DATA,4096),(STACK,8192),(SCENE,4096),(UI,0x22000),(MOVIE,8192),(NAME,4096),(TEB,4096),(DONE,4096),(base+0xA20AC30,4096),(base+0xA236000,8192)):
            map_at(a,size)
        code=CODE_BYTES
        for marker,value in ((0x1111111111111111,base),(0x2222222222222222,DATA),(0x3333333333333333,DONE+0x100),(0x4444444444444444,DONE+0x200)):
            code=code.replace(struct.pack('<Q',marker),struct.pack('<Q',value))
        uc.mem_write(CODE,code);uc.reg_write(UC_X86_REG_GS_BASE,TEB);self.q(TEB+0x48,123)
        self.q(base+0xA236BF0,SCENE);self.q(SCENE,base+0x7A3C458)
        self.q(base+0xA236FE8,UI);self.q(UI+0x21308,MOVIE)
        self.d(base+0xA20AC30+0x3B0,2);self.d(base+0xA20AC30+0x3B4,3)
        self.d(MOVIE+0x478,1);self.q(MOVIE+0x498,35);self.q(MOVIE+0x4A0,40);self.q(MOVIE+0x488,NAME)
        uc.mem_write(NAME,('Video/movie/Return/TheOculus_02.avi\0').encode('utf-16-le'))
        self.next_state=None
        def native(_uc,address,_size,_data):
            if address not in (CODE+OFF['NativeSettle'],CODE+OFF['NativeUpdate']):return
            update=address==CODE+OFF['NativeUpdate'];self.calls.append('update' if update else 'settle')
            sp=uc.reg_read(UC_X86_REG_RSP);self.assertEqual(sp&15,8)
            # A legal callee may use all caller shadow slots and volatile registers.
            uc.mem_write(sp+8,b'\xCA'*32)
            if update:
                self.assertEqual(uc.reg_read(UC_X86_REG_RCX),MOVIE)
                if self.next_state is not None:self.d(MOVIE+0x478,self.next_state)
            for i,reg in enumerate(VOL):uc.reg_write(reg,(0xA000 if update else 0xB000)+i)
            for i in range(6):uc.reg_write(UC_X86_REG_XMM0+i,0xA1230000+i if update else 0xB1230000+i)
            uc.reg_write(UC_X86_REG_EFLAGS,0x246 if update else 0x202)
            uc.reg_write(UC_X86_REG_RIP,struct.unpack('<Q',uc.mem_read(sp,8))[0]);uc.reg_write(UC_X86_REG_RSP,sp+8)
        uc.hook_add(UC_HOOK_CODE,native)
        uc.hook_add(UC_HOOK_MEM_WRITE,lambda _u,_a,a,s,_v,_d:self.writes.append((a,s)))
    def q(self,a,v):self.uc.mem_write(a,struct.pack('<Q',v))
    def d(self,a,v):self.uc.mem_write(a,struct.pack('<I',v))
    def value(self,offset):return struct.unpack('<I',self.uc.mem_read(DATA+offset,4))[0]
    def invoke(self,update=False):
        uc=self.uc;sp=STACK+0x1808;uc.mem_write(sp,struct.pack('<Q',DONE));uc.reg_write(UC_X86_REG_RSP,sp)
        for i,reg in enumerate(VOL):uc.reg_write(reg,0x123000+i)
        for i,reg in enumerate(NONVOL):uc.reg_write(reg,0x456000+i)
        for i in range(16):uc.reg_write(UC_X86_REG_XMM0+i,0x789000+i)
        uc.reg_write(UC_X86_REG_EFLAGS,0x246);uc.reg_write(UC_X86_REG_RCX,MOVIE if update else 0x123001)
        uc.emu_start(CODE+(OFF['Update'] if update else 0),DONE,count=3000)
        self.assertEqual(uc.reg_read(UC_X86_REG_RSP),sp+8)
        for i,reg in enumerate(NONVOL):self.assertEqual(uc.reg_read(reg),0x456000+i)
        if update:
            for i,reg in enumerate(VOL):self.assertEqual(uc.reg_read(reg),0xA000+i)
            for i in range(6):self.assertEqual(uc.reg_read(UC_X86_REG_XMM0+i),0xA1230000+i)
            self.assertEqual(uc.reg_read(UC_X86_REG_EFLAGS),0x246)
        for i in range(6,16):self.assertEqual(uc.reg_read(UC_X86_REG_XMM0+i),0x789000+i)
        self.assertTrue(all(STACK<=a and a+s<=STACK+8192 or DATA<=a and a+s<=DATA+56 or a==MOVIE+0x478 for a,s in self.writes))
    def test_active_movie_defers_and_natural_completion_releases_once(self):
        for base in (0x140000000,0x180000000):
            for mode in (2,6):
                for state in (1,2):
                    with self.subTest(base=hex(base),mode=mode,state=state):
                        self.setup_vm(base);self.d(base+0xA20AC30+0x3B0,mode);self.d(MOVIE+0x478,state)
                        self.invoke();self.invoke();self.assertEqual(self.calls,[]);self.assertEqual(self.value(0),1)
                        for progress in (1,2,3):
                            self.next_state=progress;self.invoke(True);self.assertNotIn('settle',self.calls)
                        self.next_state=0;self.invoke(True);self.invoke(True)
                        self.assertEqual(self.calls.count('settle'),1);self.assertEqual(self.value(0),0);self.assertEqual(self.value(36),1)
    def test_unrelated_or_absent_movie_keeps_native_handler(self):
        cases=[('scene',0),('vtable',0),('mode',0),('mode',1),('state',2),('ui',0),('controller',0),('movie',0),('movie',3),('length',34),('capacity',34),('name',0),('different',0),('terminator',0)]
        for kind,v in cases:
            with self.subTest(kind=kind,value=v):
                self.setup_vm();base=self.base
                a={'scene':base+0xA236BF0,'vtable':SCENE,'mode':base+0xA20AC30+0x3B0,'state':base+0xA20AC30+0x3B4,'ui':base+0xA236FE8,'controller':UI+0x21308,'movie':MOVIE+0x478,'length':MOVIE+0x498,'capacity':MOVIE+0x4A0,'name':MOVIE+0x488}.get(kind)
                if a is not None:(self.d if kind in ('mode','state','movie') else self.q)(a,v)
                elif kind=='different':self.uc.mem_write(NAME,b'X\0')
                else:self.uc.mem_write(NAME+70,b'X\0')
                self.invoke();self.assertEqual(self.calls,['settle']);self.assertEqual(self.value(0),0)
    def test_stale_context_cancels_and_other_thread_cannot_flush(self):
        for kind in ('scene','ui','controller','mode','state'):
            with self.subTest(kind=kind):
                self.setup_vm();self.invoke()
                a={'scene':self.base+0xA236BF0,'ui':self.base+0xA236FE8,'controller':UI+0x21308,'mode':self.base+0xA20AC30+0x3B0,'state':self.base+0xA20AC30+0x3B4}[kind]
                (self.d if kind in ('mode','state') else self.q)(a,0)
                self.next_state=0;self.invoke(True);self.assertEqual(self.calls,['update']);self.assertEqual(self.value(0),0);self.assertEqual(self.value(40),1)
        self.setup_vm();self.invoke();self.q(TEB+0x48,124);self.next_state=0;self.invoke(True)
        self.assertEqual(self.value(0),1);self.assertEqual(self.calls,['update'])
        self.q(TEB+0x48,123);self.invoke(True);self.assertEqual(self.calls,['update','update','settle'])
    def test_generated_trampolines_retain_whole_original_instructions(self):
        self.assertEqual(CODE_BYTES[OFF['NativeSettle']:OFF['NativeSettle']+11],bytes.fromhex('488BC4574881EC00010000'))
        self.assertEqual(CODE_BYTES[OFF['NativeUpdate']:OFF['NativeUpdate']+6],bytes.fromhex('40534883EC20'))

if __name__=='__main__':unittest.main()
