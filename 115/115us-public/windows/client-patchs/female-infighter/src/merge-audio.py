"""Merge the author's audio fragment into a new copy; retain baseline bytes."""
import argparse
import hashlib
import json
from pathlib import Path
import xml.etree.ElementTree as ET


def sha(data):
    return hashlib.sha256(data).hexdigest()


def parse(data):
    if b'<!DOCTYPE' in data.upper() or b'<!ENTITY' in data.upper():
        raise ValueError('DTD/entities are not audio data')
    return ET.fromstring(data)


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    for name in ('source', 'fragment', 'newkeys', 'collisions', 'output'):
        ap.add_argument('--' + name, type=Path, required=True)
    args = ap.parse_args()
    workspace = next(p for p in Path(__file__).resolve().parents if p.name == '115US')
    for path in vars(args).values():
        path.resolve().relative_to(workspace)
    if args.output.exists():
        raise ValueError('new output directory required')
    original, fragment = args.source.read_bytes(), args.fragment.read_bytes()
    root = parse(original)
    additions = parse(b'<AudioTagDatabase>' + fragment + b'</AudioTagDatabase>')
    if root.tag != 'AudioTagDatabase':
        raise ValueError('unexpected source root')
    named = {'VOICE', 'EFFECT', 'RANDOM', 'PLAYTAG'}
    if any(n.tag not in named | {'RANDOMGROUP'} for n in additions):
        raise ValueError('unknown audio registration element')
    existing = {n.attrib['ID']: n for n in root.iter() if n.tag in named and 'ID' in n.attrib}
    ids = [n.attrib.get('ID') for n in additions.iter() if n.tag in named]
    if None in ids or len(set(ids)) != len(ids):
        raise ValueError('fragment has duplicate or missing ID')
    conflict = set(ids) & set(existing)
    if conflict:
        raise ValueError('baseline ID collision: ' + repr(sorted(conflict)))
    known = set(existing) | set(ids)
    unknown_tags = sorted({n.attrib['TAG'] for n in additions.iter() if 'TAG' in n.attrib} - known)
    if unknown_tags:
        raise ValueError('unresolved TAG: ' + repr(unknown_tags))
    for group in additions.findall('RANDOMGROUP'):
        local_ids = {n.attrib['ID'] for n in group.findall('./GROUP/ITEM')}
        refs = {n.attrib['GROUP'] for n in group.findall('./PLAYTAG/ITEM')}
        if refs - local_ids:
            raise ValueError('unresolved local random GROUP')
    normalize = lambda s: s.replace('\\', '/').lower()
    files = {normalize(n.attrib['FILE']) for n in additions.iter() if 'FILE' in n.attrib}
    resources = json.loads(args.newkeys.read_text('utf-8'))
    resource_names = {normalize(n['name']) for p in resources for n in p['entries']}
    collisions = json.loads(args.collisions.read_text('utf-8'))['collisions']
    identical_native = {normalize(n['name']) for n in collisions if n['same_payload']}
    missing = sorted(files - resource_names - identical_native)
    if missing:
        raise ValueError('unresolved sound files: ' + repr(missing))
    closing = b'</AudioTagDatabase>'
    if original.count(closing) != 1:
        raise ValueError('ambiguous source closing tag')
    offset = original.index(closing)
    insertion = b'\n<!-- FI115 audio from author v1.2 -->\n' + fragment + b'\n'
    merged = original[:offset] + insertion + original[offset:]
    reread = parse(merged)
    if len(reread) != len(root) + len(additions):
        raise ValueError('readback count mismatch')
    if merged[:offset] + merged[offset + len(insertion):] != original:
        raise ValueError('baseline byte retention failure')
    args.output.mkdir(parents=True)
    (args.output / 'audio.xml').write_bytes(merged)
    manifest = [{'package': 'audio.xml', 'size': len(merged), 'output_sha256': sha(merged)}]
    (args.output / 'manifest.json').write_text(json.dumps(manifest, indent=2), 'utf-8')
    report = dict(source_sha256=sha(original), fragment_sha256=sha(fragment),
                  output_sha256=sha(merged), source_entries=len(root), added_entries=len(additions),
                  file_references=len(files), packaged_files=len(files & resource_names),
                  identical_native_files=len(files & identical_native),
                  unresolved_tags=[], unresolved_files=[], baseline_bytes_retained=True,
                  status='offline_audio_registration_not_game_acceptance')
    (args.output / 'report.json').write_text(json.dumps(report, indent=2), 'utf-8')
    print(json.dumps(report, indent=2))


if __name__ == '__main__':
    main()
