"""Complete proven missing avatar text in a scoped bundle, without invented lore.

All original cells remain identical except the string-table append. Only the
relocations for proven missing references are renamed into the mod namespace.
"""
import argparse
import hashlib
import json
from pathlib import Path
import re


def sha(data):
    return hashlib.sha256(data).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bundle', type=Path, required=True)
    parser.add_argument('--missing', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    root = Path(__file__).resolve()
    while root.name != '115US' and root != root.parent:
        root = root.parent
    for path in (args.bundle, args.missing, args.output):
        path.resolve().relative_to(root)
    if args.output.exists():
        raise ValueError('output must be new')
    manifest = json.loads((args.bundle / 'manifest.json').read_text('utf-8-sig'))
    gaps = json.loads(args.missing.read_text('utf-8-sig'))
    missing = set(gaps['new_missing_refs'])
    if len(missing) != gaps['missing_reference_count'] or gaps['preexisting_in_current_native_scripts']:
        raise ValueError('missing-reference provenance is not exclusive to this mod')
    labels = {'coat': '上衣', 'pants': '下装', 'belt': '腰带', 'cap': '帽子',
              'hair': '头发', 'face': '脸部', 'neck': '胸部', 'shoes': '鞋', 'skin': '皮肤'}
    pattern = re.compile(r'equipment/character/priest/at_avatar/([^/]+)/([^/]+)\.equ')
    texts, evidence, consumed = {}, [], set()
    for row in manifest:
        matching = [fix for fix in row['PoolFixups'] if fix['Text'] in missing]
        if not matching:
            continue
        path_match = pattern.fullmatch(row['Path'])
        if row['DataType'] != 1 or not path_match or path_match[1] not in labels:
            raise ValueError('missing text outside the proven avatar scope: ' + row['Path'])
        part, style = labels[path_match[1]], path_match[2].removeprefix('chn_')
        for fix in matching:
            reference = fix['Text']
            key_match = re.fullmatch(r'<3::((?:chn_)?(?:name|explain|flavor)[^<>]*)>', reference)
            if not key_match:
                raise ValueError('unexpected missing-reference kind: ' + reference)
            kind = key_match[1].removeprefix('chn_').split('_')[0]
            key = 'fi115_av_' + sha(reference.encode('utf-8'))[:16]
            if kind == 'name':
                value = '女圣职者' + part + '（款式' + style + '）'
            elif kind == 'explain':
                value = '女圣职者' + part + '装扮。'
            else:
                value = '女圣职者装扮。'
            if key in texts and texts[key] != value:
                raise ValueError('one reference would acquire conflicting local descriptions')
            texts[key] = value
            fix['Text'] = '<3::' + key + '>'
            consumed.add(reference)
            evidence.append({'path': row['Path'], 'original_reference': reference,
                             'replacement': fix['Text'], 'value': value,
                             'source': 'local_descriptive_text_not_official_name_or_event_lore'})
    if consumed != missing:
        raise ValueError('not all proven missing references were consumed')
    args.output.mkdir(parents=True)
    string_path = 'string/equipment.uv.str'
    found_table = False
    with (args.bundle / 'cells.bin').open('rb') as source, (args.output / 'cells.bin').open('xb') as target:
        for row in manifest:
            source.seek(row['offset'])
            data = source.read(row['size'])
            if sha(data) != row['sha256']:
                raise ValueError('source bundle cell digest changed: ' + row['Path'])
            if row['Path'] == string_path:
                if row['DataType'] != 3 or row['PoolFixups']:
                    raise ValueError('unexpected string-table encoding')
                original = data.decode('utf-16le')
                if any(re.search(r'(?m)^' + re.escape(key) + '>', original) for key in texts):
                    raise ValueError('namespace collision in native equipment strings')
                # The native STR loader terminates at NUL; preserve any trailing
                # terminators after appending, so new lines remain reachable.
                suffix = len(original) - len(original.rstrip('\0'))
                original = original.rstrip('\0')
                appended = '\r\n' + '\r\n'.join(key + '>' + texts[key] for key in sorted(texts)) + '\r\n'
                data = (original + appended + '\0' * suffix).encode('utf-16le')
                found_table = True
            row['offset'] = target.tell()
            row['size'] = len(data)
            row['sha256'] = sha(data)
            target.write(data)
    if not found_table:
        raise ValueError('equipment string table missing from bundle')
    (args.output / 'manifest.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2), 'utf-8')
    for item in args.bundle.iterdir():
        if item.name not in ('cells.bin', 'manifest.json', 'summary.json') and item.is_file():
            (args.output / item.name).write_bytes(item.read_bytes())
    summary = json.loads((args.bundle / 'summary.json').read_text('utf-8-sig'))
    summary['avatar_local_text'] = {'references_completed': len(consumed),
                                  'equipment_scripts': len({row['path'] for row in evidence}),
                                  'policy': 'descriptive_local_names_no_invented_official_or_event_text'}
    (args.output / 'summary.json').write_text(json.dumps(summary, ensure_ascii=False, indent=2), 'utf-8')
    (args.output / 'avatar-text-provenance.json').write_text(json.dumps(evidence, ensure_ascii=False, indent=2), 'utf-8')
    print(json.dumps(summary['avatar_local_text'], ensure_ascii=False))


if __name__ == '__main__':
    main()
