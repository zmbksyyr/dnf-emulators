"""Compile the author's weapon visuals and audit native motion hiding."""
import argparse
import hashlib
import json
import re
from pathlib import Path


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--bundle', type=Path, required=True)
    p.add_argument('--weapons', type=Path, required=True)
    p.add_argument('--output', type=Path, required=True)
    a = p.parse_args()
    if a.output.exists():
        raise ValueError('output exists')
    rows = json.loads((a.bundle / 'manifest.json').read_text('utf-8'))
    paths = {r['Path'].lower() for r in rows}
    prefix = 'character/priest/effect/animation/atwilloffist/weaponobject/'
    mapping = {}
    for line in a.weapons.read_text('utf-8-sig').splitlines():
        if not line.strip():
            continue
        item, name = line.split()
        item = int(item)
        if item <= 0 or not re.fullmatch(r'(axe|cross|rosary|scythe|totem)\d+', name):
            raise ValueError('invalid weapon mapping: ' + line)
        if item in mapping and mapping[item] != name:
            raise ValueError('conflicting weapon mapping')
        if any(prefix + stem + name + '.ani' not in paths for stem in ('fip_', 'fipf_')):
            raise ValueError('mapped plant ANI missing: ' + line)
        mapping[item] = name
    blob = (a.bundle / 'cells.bin').read_bytes()
    custom = next(r for r in rows if r['Path'] == 'character/priest/atpriestcustomdata.chr')
    cos = next(r for r in rows if r['Path'] == 'equipment/character/priest/atpriestweaponanimationdata.cos')
    if cos['DataType'] != 3:
        raise ValueError('native weapon COS encoding')
    text = blob[cos['offset']:cos['offset'] + cos['size']].decode('utf-16le').rstrip('\0')
    hidden = {m.lower() for m in re.findall(r'\[invisible frame info\]\s*`code`\s*`([^`]+)`\s*-1', text)}
    # Only author-added motions need the infighter's hidden held weapon.
    added = []
    for fx in custom.get('PoolFixups', []):
        name = fx['Text'].lower()
        path = 'character/priest/' + name
        if name.startswith('atanimation/') and path in paths:
            basename = name.rsplit('/', 1)[-1]
            row = next(r for r in rows if r['Path'].lower() == path)
            if row.get('native_sha256') is None:
                added.append(basename)
    missing = sorted(set(added) - hidden)
    if missing:
        raise ValueError('author motions lack native weapon hiding: ' + ','.join(missing))
    lines = ['#pragma once', '#include <cstdint>', 'namespace fi115::generated {',
             'struct WeaponVisual { std::int32_t id; const char16_t* fall; const char16_t* idle; };',
             'inline constexpr WeaponVisual weapons[] = {']
    for item, name in sorted(mapping.items()):
        lines.append(f'    {{{item},u"fipf_{name}",u"fip_{name}"}},')
    lines += ['};', '}']
    a.output.mkdir(parents=True)
    (a.output / 'weapons.generated.h').write_text('\n'.join(lines)+'\n', 'utf-8')
    report = {'status': 'offline_verified', 'weapon_ids': len(mapping), 'author_map_sha256': hashlib.sha256(a.weapons.read_bytes()).hexdigest(),
              'native_hidden_author_motions': sorted(set(added)), 'missing_hiding': missing,
              'hiding_source': cos['Path'], 'hiding_sha256': cos['sha256']}
    (a.output / 'weapon-map-report.json').write_text(json.dumps(report, indent=2), 'utf-8')
    print(json.dumps(report))


if __name__ == '__main__':
    main()
