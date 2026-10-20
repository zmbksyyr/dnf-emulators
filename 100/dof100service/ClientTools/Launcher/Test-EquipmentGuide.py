"""Execute the shipped bridge with synthetic Win64 callees; never attach to a game."""
from pathlib import Path
import re
import struct
import unittest
from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE, UC_HOOK_MEM_WRITE
from unicorn.x86_const import (
    UC_X86_REG_RAX, UC_X86_REG_RBX, UC_X86_REG_RCX, UC_X86_REG_RDX,
    UC_X86_REG_RSI, UC_X86_REG_RDI, UC_X86_REG_RBP, UC_X86_REG_RSP,
    UC_X86_REG_R8, UC_X86_REG_R9, UC_X86_REG_R10, UC_X86_REG_R11,
    UC_X86_REG_R12, UC_X86_REG_R13, UC_X86_REG_R14, UC_X86_REG_R15,
)


class EquipmentGuide(unittest.TestCase):
    def run_bridge(self, dungeon=100000002, success=False, cleared=(), current=None,
                   quest_manager=True, popup=True):
        image, code_at, nav = 0x140000000, 0x160000000, 0x200000000
        stack, stop, objects = 0x210000000, 0x220000000, 0x230000000
        source = Path(__file__).with_name("EquipmentGuideStub.cs").read_text(encoding="utf8")
        code = bytes.fromhex(re.search(r'Code="([0-9A-F]+)"', source)[1])
        placeholder = struct.pack("<Q", 0x1111111111111111)
        self.assertEqual(code.count(placeholder), 1)
        code = code.replace(placeholder, struct.pack("<Q", image))
        uc = Uc(UC_ARCH_X86, UC_MODE_64)
        pages = set()

        def mapped(address, size):
            for page in range(address & ~4095, (address + size + 4095) & ~4095, 4096):
                if page not in pages:
                    uc.mem_map(page, 4096)
                    pages.add(page)

        for address, size in [(code_at, len(code)), (nav, 0x73000), (stack, 0x4000),
                              (stop, 1), (objects, 4096), (image + 0xA237000, 4096)]:
            mapped(address, size)
        uc.mem_write(code_at, code)
        native, quest, dialog = (image + n for n in (0x4F0B0B0, 0x30199C0, 0x4979FD0))
        for address in (native, quest, dialog):
            mapped(address, 1)
            uc.mem_write(address, b"\xc3")

        def qwrite(address, value):
            uc.mem_write(address, struct.pack("<Q", value))

        def qread(address):
            return struct.unpack("<Q", uc.mem_read(address, 8))[0]

        qwrite(image + 0xA2370D0, objects + 0x500 if quest_manager else 0)
        qwrite(image + 0xA237FE8, objects + 0x600 if popup else 0)
        if current is not None:
            kind, target = current
            qwrite(nav + 0x72b70, 1)
            qwrite(nav + 0x72b68, objects)
            qwrite(objects, objects + 0x100)
            qwrite(objects + 0x118, objects + 0x200)
            uc.mem_write(objects + 0x200, struct.pack("<III", kind, 0, target))

        saved = {register: 0x1122334400000000 + index for index, register in enumerate(
            (UC_X86_REG_RBX, UC_X86_REG_RSI, UC_X86_REG_RDI, UC_X86_REG_RBP,
             UC_X86_REG_R12, UC_X86_REG_R13, UC_X86_REG_R14, UC_X86_REG_R15))}
        for register, value in saved.items():
            uc.reg_write(register, value)
        initial_sp = stack + 0x3008
        qwrite(initial_sp, stop)
        uc.reg_write(UC_X86_REG_RSP, initial_sp)
        uc.reg_write(UC_X86_REG_RCX, nav)
        uc.reg_write(UC_X86_REG_RDX, dungeon)
        calls, checks, messages = [], [], []

        def execute(machine, address, size, unused):
            if address not in (native, quest, dialog):
                return
            sp = machine.reg_read(UC_X86_REG_RSP)
            self.assertEqual(sp % 16, 8, "Win64 call stack alignment")
            # Every mocked native call uses all 32 bytes of its shadow space.
            machine.mem_write(sp + 8, b"\xCC" * 32)
            rcx, rdx = (machine.reg_read(r) for r in (UC_X86_REG_RCX, UC_X86_REG_RDX))
            result = 0
            if address == native:
                calls.append((rcx, rdx))
                result = int(success)
                if current == (2, dungeon):
                    qwrite(nav + 0x72b70, 0)  # native cancellation owns this change
            elif address == quest:
                self.assertEqual(rcx, objects + 0x500)
                checks.append(rdx)
                result = int(rdx in cleared)
            else:
                self.assertEqual((rcx, rdx, machine.reg_read(UC_X86_REG_R9)), (objects + 0x600, 0x503, 0))
                at = machine.reg_read(UC_X86_REG_R8)
                text = bytearray()
                for index in range(512):
                    char = machine.mem_read(at + index * 2, 2)
                    if char == b"\0\0":
                        break
                    text.extend(char)
                else:
                    self.fail("feedback text is not bounded and terminated")
                messages.append(text.decode("utf-16le"))
                result = 0xDEADBEEF  # must not replace the original navigation result
            for register in (UC_X86_REG_RCX, UC_X86_REG_RDX, UC_X86_REG_R8,
                             UC_X86_REG_R9, UC_X86_REG_R10, UC_X86_REG_R11):
                machine.reg_write(register, 0xBADF00D)
            machine.reg_write(UC_X86_REG_RAX, result)

        def writes(machine, access, address, size, value, unused):
            self.assertTrue(stack <= address < address + size <= stack + 0x4000,
                            "bridge must not mutate route, quest or resource state")

        uc.hook_add(UC_HOOK_CODE, execute)
        uc.hook_add(UC_HOOK_MEM_WRITE, writes)
        uc.emu_start(code_at, stop, count=3000)
        self.assertEqual(calls, [(nav, dungeon)], "native navigation called once with original arguments")
        self.assertEqual(uc.reg_read(UC_X86_REG_RAX), int(success))
        self.assertEqual(uc.reg_read(UC_X86_REG_RSP), initial_sp + 8)
        for register, value in saved.items():
            self.assertEqual(uc.reg_read(register), value, "nonvolatile register preserved")
        return checks, messages

    def test_locked_and_unreachable_feedback(self):
        for cleared, expected, queries in [
            ((), "准备就绪", [3515]),
            ((12102,), "准备就绪", [3515]),
            ((3515,), "序幕", [3515, 12102]),
            ((3515, 12102), "未找到", [3515, 12102]),
        ]:
            with self.subTest(cleared=cleared):
                checks, messages = self.run_bridge(cleared=cleared)
                self.assertEqual(checks, queries)
                self.assertEqual(len(messages), 1)
                self.assertIn(expected, messages[0])

    def test_native_success_cancellation_and_other_dungeons(self):
        for options in [
            dict(success=True),
            dict(current=(2, 100000002)),
            dict(dungeon=100000177), dict(dungeon=100000176),
            dict(dungeon=100000007), dict(dungeon=0),
        ]:
            with self.subTest(options=options):
                self.assertEqual(self.run_bridge(**options), ([], []))
        for current in [(2, 100000177), (1, 100000002)]:
            with self.subTest(current=current):
                self.assertIn("准备就绪", self.run_bridge(current=current)[1][0])

    def test_unavailable_managers(self):
        self.assertEqual(self.run_bridge(popup=False)[1], [])
        checks, messages = self.run_bridge(quest_manager=False)
        self.assertEqual(checks, [])
        self.assertIn("未找到", messages[0])


if __name__ == "__main__":
    unittest.main()
