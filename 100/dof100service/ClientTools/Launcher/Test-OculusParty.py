"""Emulate the generated N9 compatibility stub; no game or process attachment."""
from pathlib import Path
import hashlib
import re
import unittest

from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_MEM_READ
from unicorn.x86_const import UC_X86_REG_RAX, UC_X86_REG_RBX, UC_X86_REG_RCX, UC_X86_REG_RDX, UC_X86_REG_RSP

ROOT = Path(__file__).resolve().parent
CODE, STACK, PARTY, OUTPUT, RETURN = 0x100000, 0x200000, 0x300000, 0x400000, 0x500000


def generated():
    source = (ROOT / 'Stubs.cs').read_text(encoding='utf-8-sig')
    return bytes.fromhex(re.search(r'const string OculusPartyType="([0-9A-F]+)"', source)[1])


class OculusPartyTests(unittest.TestCase):
    def test_only_the_post_type_read_uses_the_new_stub(self):
        source = (ROOT / 'SceneCompatSites.cs').read_text(encoding='utf-8-sig')
        matches = re.findall(r'\(0x([0-9A-F]+),"([0-9A-F]+)",Stubs.OculusPartyType,0x([0-9A-F]+)\)', source)
        self.assertEqual(matches, [('34083D0', 'E83B07C701', '5078B10')])
        self.assertIn('(0x34071BD,"E84E19C701",Stubs.Absent8,0x5078B10)', source)

    def test_already_decoded_oculus_type_and_legacy_defaults(self):
        code = generated()
        for kind in (0, 1, 4, 5, 6, 7, 8, 255):
            with self.subTest(kind=kind):
                uc = Uc(UC_ARCH_X86, UC_MODE_64)
                for address in (CODE, STACK, PARTY, OUTPUT, RETURN):
                    uc.mem_map(address, 4096)
                uc.mem_write(CODE, code)
                before = bytearray([0xA5] * 256)
                before[0x92] = kind
                uc.mem_write(PARTY, bytes(before))
                uc.mem_write(OUTPUT, b'\xCC\xDD')
                sp = STACK + 0x800
                uc.mem_write(sp, RETURN.to_bytes(8, 'little'))
                uc.reg_write(UC_X86_REG_RSP, sp)
                uc.reg_write(UC_X86_REG_RBX, PARTY)
                uc.reg_write(UC_X86_REG_RCX, OUTPUT)
                uc.reg_write(UC_X86_REG_RDX, 0x12345678)
                reads = []
                uc.hook_add(UC_HOOK_MEM_READ, lambda _u, _a, address, size, _v, _d: reads.append((address, size)))
                uc.emu_start(CODE, RETURN, count=32)
                self.assertEqual(uc.mem_read(OUTPUT, 2), bytes((6 if kind == 6 else 0, 0xDD)))
                self.assertEqual(uc.reg_read(UC_X86_REG_RAX), 1)
                self.assertEqual(uc.reg_read(UC_X86_REG_RBX), PARTY)
                self.assertEqual(uc.reg_read(UC_X86_REG_RCX), OUTPUT)
                self.assertEqual(uc.reg_read(UC_X86_REG_RDX), 0x12345678)
                self.assertEqual(uc.mem_read(PARTY, 256), bytes(before))
                self.assertEqual(reads, [(PARTY + 0x92, 1), (sp, 8)])


if __name__ == '__main__':
    print('OculusPartyType SHA256=' + hashlib.sha256(generated()).hexdigest().upper())
    unittest.main()
