"""Build an isolated, hash-locked candidate; never writes into the source client.

Repairs the combined DLL's CN-font descriptor alias, adds Tahoma to the
existing main-menu-only font filter, and withdraws the previous size trial.
This is a candidate, not a claim of visual parity with the CN client.
"""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import struct
import zipfile

import pefile
from capstone import Cs, CS_ARCH_X86, CS_MODE_64


DLL_SHA = '5b4a90994d2ba59441f7f96d3dc6bc37a40c3f8e9267db38e43b41fbc64b1147'
EXE_SHA = '89b489f79415505b92f57f6376e28d90db7b0166730dfea1c3bb01c67ca0f1f8'
BASELINE_SHA = '1ea08a76cde1bf098aaef2e1a8c8e0e683b20c54be49be190ec9e4d7447b58e4'


def digest(data):
    return hashlib.sha256(data).hexdigest()


def build(client, output, backup):
    if output.exists() or backup.exists():
        raise ValueError('Output and backup must be new directories')
    source = client.resolve()
    for path in (output.resolve(), backup.resolve()):
        if path == source or source in path.parents:
            raise ValueError('Output/backup cannot be inside source client')
    original = (client / 'dinput8.dll').read_bytes()
    exe_original = (client / 'DFO.exe').read_bytes()
    if digest(original) != DLL_SHA or digest(exe_original) != EXE_SHA:
        raise ValueError('Client version changed; refuse stale binary patch')

    dll = bytearray(original)
    before = 'Noto Sans SC Regular'.encode('utf-16le') + b'\0\0'
    # The live US registry has no SC Regular alias. It resolves KR Medium
    # to enum 12, the identity already expected by these private importers.
    # The explicit CN OTF path and font bytes remain unchanged.
    after = ('Noto Sans KR Medium'.encode('utf-16le') + b'\0\0').ljust(len(before), b'\0')
    if original.count(before) != 2 or len(after) != len(before):
        raise ValueError('Unexpected family-string layout')
    mutations = []
    start = 0
    for _ in range(2):
        pos = original.index(before, start)
        dll[pos:pos + len(before)] = after
        mutations.append({'offset': pos, 'before': before.hex(), 'after': after.hex()})
        start = pos + len(before)

    pe = pefile.PE(data=original, fast_load=True)
    rva, fallback = 0x106ec, 0x10956
    pos = pe.get_offset_from_rva(rva)
    expected = bytes.fromhex('8d42f4a9f9ffffff0f855c02000083fa120f8453020000')
    if original[pos:pos + len(expected)] != expected:
        raise ValueError('Unexpected menu-family guard')
    # Preserve existing 12/14/16 and add only 26 (Tahoma). The enclosing
    # menu-root/widget/vtable guards still limit this change to the main menu.
    mask = sum(1 << family for family in (12, 14, 16, 26))
    replacement = (b'\x83\xfa\x1a\x0f\x87' + struct.pack('<i', fallback - (rva + 9))
                   + b'\xb8' + struct.pack('<I', mask) + b'\x0f\xa3\xd0\x0f\x83'
                   + struct.pack('<i', fallback - (rva + 23)))
    if len(replacement) != len(expected):
        raise ValueError('Menu patch size mismatch')
    dll[pos:pos + len(expected)] = replacement
    mutations.append({'offset': pos, 'before': expected.hex(), 'after': replacement.hex()})
    decoder = Cs(CS_ARCH_X86, CS_MODE_64)
    instructions = list(decoder.disasm(replacement, pe.OPTIONAL_HEADER.ImageBase + rva))
    if sum(i.size for i in instructions) != len(expected):
        raise ValueError('Incomplete instruction decoding')
    disassembly = [f'{i.address:x}: {i.mnemonic} {i.op_str}' for i in instructions]
    pe.close()

    restored = bytearray(dll)
    for change in mutations:
        offset = change['offset']
        data = bytes.fromhex(change['before'])
        restored[offset:offset + len(data)] = data
    if bytes(restored) != original:
        raise ValueError('Unexpected DLL changes')

    exe = bytearray(exe_original)
    for offset in (0x91856bf, 0x91856c3):
        if exe[offset:offset + 4] != struct.pack('<f', 1.0):
            raise ValueError('Unexpected size trial bytes')
        exe[offset:offset + 4] = struct.pack('<f', 1.1)
    if digest(exe) != BASELINE_SHA:
        raise ValueError('Size rollback does not match prior baseline')

    backup.mkdir(parents=True)
    output.mkdir(parents=True)
    for name in ('DFO.exe', 'dinput8.dll'):
        shutil.copy2(client / name, backup / name)
    (output / 'DFO.exe').write_bytes(exe)
    (output / 'dinput8.dll').write_bytes(dll)
    font = client / 'Fonts/menu-cn-regular.otf'
    record = {'status': 'candidate-not-installed-not-visually-accepted',
              'source': str(client), 'backup': str(backup),
              'source_dll_sha256': DLL_SHA, 'candidate_dll_sha256': digest(dll),
              'source_exe_sha256': EXE_SHA, 'candidate_exe_sha256': digest(exe),
              'mutations': mutations, 'menu_guard_disassembly': disassembly,
              'menu_families': [12, 14, 16, 26],
              'cn_font_unchanged_sha256': digest(font.read_bytes()),
              'scope': 'Private HUD/menu font import; main-menu Tahoma; withdraw size trial. Equipment body and personal-stat layout not changed.'}
    (output / '修改记录.json').write_text(json.dumps(record, ensure_ascii=False, indent=2), encoding='utf-8')
    manifest = {'schema': 2, 'id': 'qol.font-family-compat', 'version': '0.1.0-candidate',
                'name': '国服字体名称兼容候选', 'author': '本地整合',
                'description': '仅修复现有组合DLL的私有字体名称与菜单Tahoma入口；不新增自动加载槽。字号回退单独处理。',
                'permissions': ['client.file.write'],
                'layers': {'client': {'ops': [{'kind': 'file.replace', 'target': 'dinput8.dll',
                  'source': 'client/dinput8.dll', 'size': len(dll), 'sha256': digest(dll)}]}}}
    with zipfile.ZipFile(output / 'font-family-compat.mod.zip', 'w', zipfile.ZIP_DEFLATED) as archive:
        archive.writestr('mod.json', json.dumps(manifest, ensure_ascii=False, indent=2))
        archive.writestr('client/dinput8.dll', dll)
    print(json.dumps(record, ensure_ascii=False, indent=2))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--client', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--backup', type=Path, required=True)
    args = parser.parse_args()
    build(args.client, args.output, args.backup)
