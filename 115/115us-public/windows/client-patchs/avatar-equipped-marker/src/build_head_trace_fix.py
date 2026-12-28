"""Hash-locked withdrawal of a proven unsafe diagnostic; writes new output only."""
import argparse
import ctypes as c
import hashlib
import json
from pathlib import Path
import zipfile
import pefile
from capstone import Cs, CS_ARCH_X86, CS_MODE_64

OLD = 'efc82ed6727917d51f0833ebb462154b89cd1b81f4eb6997573e695b38d2aa2b'
RVA = 0x6a50
PATCH = bytes.fromhex('31c0c3')  # xor eax,eax; ret: diagnostic never consumes text

def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--source', type=Path, required=True)
    ap.add_argument('--previous-package', type=Path, required=True)
    ap.add_argument('--output', type=Path, required=True)
    a = ap.parse_args()
    for path in (a.source, a.previous_package, a.output):
        if not path.resolve().is_relative_to(Path('D:/DFO/115US')):
            raise ValueError('workspace paths only')
    original = a.source.read_bytes()
    if hashlib.sha256(original).hexdigest() != OLD:
        raise ValueError('unknown DLL, refuse patch')
    pe = pefile.PE(data=original)
    pos = pe.get_offset_from_rva(RVA)
    before = original[pos:pos+16]
    if before.hex() != '40534883ec20488bd94885c9747d488d':
        raise ValueError('diagnostic function identity changed: '+before.hex())
    if not any(x.struct.BeginAddress == RVA for x in pe.DIRECTORY_ENTRY_EXCEPTION):
        raise ValueError('not a verified function entry')
    modified = bytearray(original)
    modified[pos:pos+3] = PATCH
    # Prove only the reviewed entry bytes changed and the original is recoverable.
    restored = bytearray(modified)
    restored[pos:pos+3] = original[pos:pos+3]
    assert restored == original
    assert sum(x != y for x,y in zip(original,modified)) == 3
    decoded = [(x.mnemonic,x.op_str) for x in Cs(CS_ARCH_X86, CS_MODE_64).disasm(PATCH, RVA)]
    assert decoded == [('xor','eax, eax'),('ret','')]
    a.output.mkdir(parents=True, exist_ok=False)
    (a.output/'dinput8.dll').write_bytes(modified)
    # Execute only the three-byte classifier in private scratch memory. The game
    # DLL is never loaded, so its DllMain cannot patch this diagnostic process.
    k = c.WinDLL('kernel32',use_last_error=True)
    k.VirtualAlloc.argtypes=[c.c_void_p,c.c_size_t,c.c_uint32,c.c_uint32]
    k.VirtualAlloc.restype=c.c_void_p
    k.VirtualFree.argtypes=[c.c_void_p,c.c_size_t,c.c_uint32]
    k.VirtualProtect.argtypes=[c.c_void_p,c.c_size_t,c.c_uint32,c.POINTER(c.c_uint32)]
    memory=k.VirtualAlloc(None,4096,0x3000,0x04)
    if not memory: raise c.WinError(c.get_last_error())
    try:
        c.memmove(memory,bytes(modified[pos:pos+3]),3)
        old=c.c_uint32()
        if not k.VirtualProtect(memory,4096,0x20,c.byref(old)): raise c.WinError(c.get_last_error())
        fn=c.CFUNCTYPE(c.c_bool,c.c_void_p)(memory)
        text=c.create_unicode_buffer('Creature Deemo')
        probes=[0,1,0x101,0xffff,0x10000,0x7fffffffffff,c.addressof(text)]
        for pointer in probes:
            assert fn(pointer) is False, hex(pointer)
    finally:
        k.VirtualFree(memory,0,0x8000)
    with zipfile.ZipFile(a.previous_package) as z:
        manifest=json.loads(z.read('mod.json'))
        assert hashlib.sha256(z.read('client/dinput8.dll')).hexdigest()==OLD
        manifest['version']='1.1.5-head-trace-crash-fix'
        manifest['name']='神兽与宿主组合：进城文字诊断崩溃修复'
        manifest['description']='停用未闭环ABI的文字诊断分类器；组合DLL仅三字节改变，原生功能与资源原字节保留；实机待验收。'
        digest=hashlib.sha256(modified).hexdigest()
        for op in manifest['layers']['client']['ops']:
            if op['target']=='dinput8.dll':
                op.update(sha256=digest,size=len(modified))
        with zipfile.ZipFile(a.output/'head-trace-fix.mod.zip','w',zipfile.ZIP_DEFLATED) as dst:
            for info in z.infolist():
                data=z.read(info.filename)
                if info.filename=='mod.json': data=(json.dumps(manifest,ensure_ascii=False,indent=2)+'\n').encode()
                if info.filename=='client/dinput8.dll': data=modified
                dst.writestr(info.filename,data)
    report=dict(source_sha256=OLD,sha256=digest,bytes=len(modified),rva=hex(RVA),offset=pos,
                before=original[pos:pos+3].hex(),after=PATCH.hex(),changed_bytes=3,
                tests='function boundary, exact rollback, only 3 changed bytes, decoded return false, 7 pointer probes passed')
    (a.output/'验证清单.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps(report,ensure_ascii=False))

if __name__=='__main__': main()
