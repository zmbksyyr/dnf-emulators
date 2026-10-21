"""Emulate the pinned native constructor fix; never attach to a game process."""
from pathlib import Path
import re
import unittest
from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_MEM_WRITE
from unicorn.x86_const import UC_X86_REG_RAX, UC_X86_REG_RBX, UC_X86_REG_RCX, UC_X86_REG_RDX, UC_X86_REG_RSP, UC_X86_REG_EFLAGS


class UniqueAvatarReset(unittest.TestCase):
    def test_pending_flag_is_initialized_without_bypassing_business_checks(self):
        source = (Path(__file__).resolve().parents[2] / 'ClientTools/Launcher/UniqueAvatarCompatibility.cs').read_text(encoding='utf-8-sig')
        original = bytes.fromhex(re.search(r'UniqueAvatarResetOriginal="([0-9A-F]+)"', source)[1])
        fixed = bytes.fromhex(re.search(r'UniqueAvatarResetFixed="([0-9A-F]+)"', source)[1])
        self.assertEqual(14, len(original))
        self.assertEqual(len(original), len(fixed))
        for poison in (1, 0x7C, 0xFF):
            for code, repaired in ((original, False), (fixed, True)):
                with self.subTest(poison=poison, repaired=repaired):
                    uc = Uc(UC_ARCH_X86, UC_MODE_64)
                    uc.mem_map(0x100000, 0x1000)
                    uc.mem_map(0x200000, 0x1000)
                    uc.mem_write(0x100000, code)
                    before = bytearray([0xA5] * 0x718)
                    before[0x715] = poison
                    uc.mem_write(0x200000, bytes(before))
                    registers = {UC_X86_REG_RBX: 0x200000, UC_X86_REG_RAX: 0x1122334455667788,
                                 UC_X86_REG_RCX: 1234, UC_X86_REG_RDX: 9876, UC_X86_REG_RSP: 0x200F00, UC_X86_REG_EFLAGS: 0x202}
                    for register, value in registers.items():
                        uc.reg_write(register, value)
                    writes = []
                    uc.hook_add(UC_HOOK_MEM_WRITE, lambda _u, _a, address, size, _value, _data: writes.append((address, size)))
                    uc.emu_start(0x100000, 0x100000 + len(code))
                    actual = bytes(uc.mem_read(0x200000, 0x718))
                    self.assertEqual(0, actual[0x714])
                    self.assertEqual(0, actual[0x716])
                    self.assertEqual(0 if repaired else poison, actual[0x715])
                    self.assertEqual(bytes(before[:0x714]), actual[:0x714])
                    if repaired:
                        self.assertEqual([(0x200714, 4)], writes)
                        self.assertEqual(0, actual[0x717])  # allocation padding
                    else:
                        self.assertEqual(before[0x717], actual[0x717])
                    for register, value in registers.items():
                        self.assertEqual(value, uc.reg_read(register))


if __name__ == '__main__':
    unittest.main()
