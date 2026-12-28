"""Build isolated HUD ANI and exact US guards from existing independent evidence."""
import argparse
import hashlib
import importlib.util
import json
import shutil
import struct
from pathlib import Path


def module(path):
    spec = importlib.util.spec_from_file_location(path.stem, path)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def main():
    p = argparse.ArgumentParser(description=__doc__)
    for name in ('bundle', 'evidence', 'exe', 'bindings-tool', 'npk-tool', 'ui-npk', 'output'):
        p.add_argument('--' + name, type=Path, required=True)
    p.add_argument('--expected-exe-sha256', required=True)
    a = p.parse_args()
    if a.output.exists():
        raise ValueError('output exists')
    raw = a.exe.read_bytes()
    if hashlib.sha256(raw).hexdigest() != a.expected_exe_sha256:
        raise ValueError('EXE identity mismatch')
    pe = module(a.bindings_tool).PE(raw)
    expected_ida = '1d3948784e5e0f77ed744017bf82bf0c50de9421423f9e59f6f70aed609d8ffa'
    functions = {'Original': 0x14304a3e0, 'Load': 0x144724390, 'Tick': 0x146b34310,
                 'Draw': 0x146b456f0, 'Position': 0x145385500, 'Widget': 0x14538df70,
                 'IconAppend': 0x143054300, 'IconRemove': 0x143049cd0}
    guards = []
    for name, ea in functions.items():
        found = []
        for source in a.evidence.glob('*/functions.json'):
            identity = json.loads((source.parent / 'identity.json').read_text('utf-8'))
            if identity.get('sha256') != expected_ida:
                continue
            for row in json.loads(source.read_text('utf-8')):
                if row.get('ea', '').lower() == hex(ea) and row.get('function_start', '').lower() == hex(ea):
                    found.append(bytes.fromhex(row['bytes']))
        if not found or len(set(found)) != 1 or pe.read(ea, len(found[0]), executable=True) != found[0]:
            raise ValueError('HUD guard mismatch: ' + name)
        guards.append({'entry': name, 'rva': ea - pe.base, 'before': found[0].hex()})
    site = a.evidence / 'hud-callsite-bytes-v291'
    if json.loads((site / 'identity.json').read_text('utf-8'))['sha256'] != expected_ida:
        raise ValueError('callsite evidence identity')
    before = (site / '0x14555ACB8.bin').read_bytes()
    if before[:4] != bytes.fromhex('488bcee8') or pe.read(0x14555acb8, len(before), True) != before or \
            0x14555acc0 + struct.unpack_from('<i', before, 4)[0] != functions['Original']:
        raise ValueError('callsite instructions/target mismatch')
    npk = module(a.npk_tool)
    hud_path = 'sprite/character/priest/effect/attension/fihud.img'
    entries = npk.read_index(a.ui_npk)
    if hud_path not in entries:
        raise ValueError('FIHud.img absent')
    offset, length = entries[hud_path]
    with a.ui_npk.open('rb') as f:
        f.seek(offset)
        header = f.read(32)
    if not header.startswith(b'Neople Img File') or length < 32 or struct.unpack_from('<I', header, 28)[0] < 52:
        raise ValueError('FIHud frame count')
    rows = json.loads((a.bundle / 'manifest.json').read_text('utf-8'))
    blob = (a.bundle / 'cells.bin').read_bytes()
    template = next(r for r in rows if r['Path'] == 'character/priest/effect/animation/atwilloffist/weaponobject/fiplantedweapon.ani')
    source = blob[template['offset']:template['offset'] + template['size']]
    values = [(source[i], struct.unpack_from('<i', source, i+1)[0]) for i in range(0, len(source), 5)]
    if values != [(3,0),(0,0),(3,0),(0,1),(3,0),(6,0),(3,0),(3,0),(3,0),(0,0),(0,304),(3,0),(0,-259),(0,-325),(3,0),(0,1400)]:
        raise ValueError('single-frame template changed')
    shutil.copytree(a.bundle, a.output)
    output_blob = bytearray(blob)
    names = {r['Path'].lower() for r in rows}
    for frame in range(52):
        path = f'character/priest/effect/animation/fi115hud/frame{frame:02d}.ani'
        if path in names:
            raise ValueError('HUD path collision')
        data = bytearray(source)
        for at, value in ((51, frame), (61, 0), (66, 0), (76, 60000)):
            struct.pack_into('<i', data, at, value)
        fixups = [dict(f) for f in template['PoolFixups']]
        next(f for f in fixups if f['Offset'] == 26)['Text'] = 'Character/Priest/Effect/ATTension/FIHud.img'
        rows.append({'Path': path, 'offset': len(output_blob), 'size': len(data),
                     'sha256': hashlib.sha256(data).hexdigest(), 'PoolFixups': fixups, 'DataType': 1, 'native_sha256': None})
        output_blob.extend(data)
    (a.output / 'cells.bin').write_bytes(output_blob)
    (a.output / 'manifest.json').write_text(json.dumps(rows, ensure_ascii=False, indent=2), 'utf-8')
    summary = json.loads((a.output / 'summary.json').read_text('utf-8'))
    summary['edits'] = len(rows)
    (a.output / 'summary.json').write_text(json.dumps(summary, ensure_ascii=False, indent=2), 'utf-8')
    lines = ['#pragma once', '#include "hud_renderer.h"', 'namespace fi115::generated {', 'inline constexpr HudGuard hud_guards[] = {']
    for g in guards:
        data = bytes.fromhex(g['before'])
        lines.append('    {HudEntry::%s,0x%x,{%s},%d},' % (g['entry'], g['rva'], ','.join(hex(b) for b in data), len(data)))
    lines += ['};', f'inline constexpr std::uint32_t hud_call_rva = 0x{0x14555acb8-pe.base:x};',
              'inline constexpr unsigned char hud_call_before[8] = {' + ','.join(hex(b) for b in before[:8]) + '};', '}']
    (a.output / 'hud.generated.h').write_text('\n'.join(lines)+'\n', 'utf-8')
    report = {'status': 'offline_verified', 'guards': guards, 'call_before': before.hex(),
              'exe_sha256': a.expected_exe_sha256, 'ida_sha256': expected_ida, 'hud_img': hud_path,
              'frames_available': struct.unpack_from('<I', header, 28)[0], 'added_ani': 52, 'pvf_edits': len(rows)}
    (a.output / 'hud-report.json').write_text(json.dumps(report, indent=2), 'utf-8')
    print(json.dumps(report))


if __name__ == '__main__':
    main()
