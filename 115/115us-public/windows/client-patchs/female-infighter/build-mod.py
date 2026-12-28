#!/usr/bin/env python3
"""Build DLL or offline full-content candidates; never install a client."""
import argparse
import hashlib
import json
import struct
import zipfile
from pathlib import Path, PurePosixPath

HERE = Path(__file__).resolve().parent
DIST = HERE / "dist"
DLL = DIST / "FemaleInfighter115.dll"
VERSION = "0.1.0-candidate"


def sha(data):
    return hashlib.sha256(data).hexdigest()


def file_sha(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def safe_path(name):
    name = name.replace('\\', '/')
    p = PurePosixPath(name)
    if not name or p.is_absolute() or any(x in ('', '.', '..') for x in name.split('/')) or ':' in name:
        raise ValueError('unsafe package path: ' + name)
    return name


def escape_fixup(text):
    return text.replace('\\', '\\\\').replace('\n', '\\n').replace('\r', '\\r').replace('\t', '\\t')


def validate_native_str(path, data):
    text = data.decode('utf-16le')
    if not text.endswith('\0\0') or '\0' in text[:-2]:
        raise ValueError('STR requires two final NULs and no embedded NUL: ' + path)
    for line in text[:-2].splitlines():
        if line.startswith('fi115_') and len(line.split('>', 1)[0]) > 40:
            raise ValueError('Generated STR key exceeds native 40-character limit: ' + path)


def validate_creation_count(row, data):
    if row['Path'].lower() != 'character/priest/atpriest.chr':
        return
    tags = {fx['Text']: fx['Offset'] - 1 for fx in row['PoolFixups']
            if data[fx['Offset'] - 1] == 3}
    start = tags['[growtype name]'] + 5
    end = tags['[growtype name translation]']
    names = (end - start) // 5
    count_at = tags['[max grow count]'] + 5
    count = struct.unpack_from('<I', data, count_at + 1)[0]
    if data[count_at] != 0 or count != names - 1 or count not in (4, 5):
        raise ValueError('Creation UI count must exclude base class and select a 4/5-button layout')


def build_tree(args, archive, manifest, dll_data):
    bundle = args.bundle
    rows = json.loads((bundle / 'manifest.json').read_text('utf-8'))
    summary = json.loads((bundle / 'summary.json').read_text('utf-8'))
    if summary['uncompiled_inputs'] or summary['id_conflicts'] or len(rows) != summary['edits']:
        raise ValueError('PVF inputs have unresolved compilation/ID/count errors')
    report = {
        'status': 'offline_integration_candidate_not_deployable',
        'bundle': str(bundle.resolve()),
        'manifest_sha256': file_sha(bundle / 'manifest.json'),
        'cells_sha256': file_sha(bundle / 'cells.bin'),
        'pvf_entries': len(rows), 'data_types': {}, 'fixups': 0, 'resources': [],
        'unmerged_common_paths': summary['unmerged_common_paths'],
        'runtime_and_server_acceptance': 'pending',
    }
    seen = set()
    blob_size = (bundle / 'cells.bin').stat().st_size
    resource_sources = []
    for resource_manifest in args.resource_manifest:
        for row in json.loads(resource_manifest.read_text('utf-8')):
            target = safe_path(row['package'])
            source = resource_manifest.parent / target
            if source.stat().st_size != row['size'] or file_sha(source) != row['output_sha256']:
                raise ValueError('resource checksum mismatch: ' + str(source))
            resource_sources.append((target, source, row['output_sha256'], row['size'], 'file.replace'))
    if args.new_resources:
        root = args.new_resources
        for row in json.loads((root / 'newkeys-manifest.json').read_text('utf-8')):
            source = root / safe_path(row['file'])
            if source.stat().st_size != row['size'] or file_sha(source) != row['sha256']:
                raise ValueError('new resource checksum mismatch: ' + str(source))
            # SoundPacks use their original resource namespace and directory.
            target = ('SoundPacks/' if 'sound' in source.stem else 'ImagePacks2/') + source.name
            resource_sources.append((target, source, row['sha256'], row['size'], 'file.add'))
    for target, source, digest, size, kind in resource_sources:
        key = target.lower()
        if key in seen:
            raise ValueError('duplicate client target: ' + target)
        seen.add(key)
        manifest['layers']['client']['ops'].append({
            'kind': kind, 'target': target, 'source': 'client/' + target,
            'size': size, 'sha256': digest,
        })
        report['resources'].append({'target': target, 'sha256': digest, 'size': size, 'source': str(source)})
    manifest['version'] = args.version
    manifest['name'] = '女蓝拳 115US 离线整合候选'
    manifest['description'] = '包含PVF、插件及已核对资源的离线整合候选；运行与服务端闭环未完成，禁止直接实装。'
    manifest['permissions'].append('pvf.merge')
    manifest['layers']['pvf'] = {'ops': [{'kind': 'tree'}]}
    seen.clear()
    with zipfile.ZipFile(archive, 'x', zipfile.ZIP_DEFLATED, compresslevel=6) as z, (bundle / 'cells.bin').open('rb') as stream:
        for row in rows:
            path = safe_path(row['Path'])
            if path.lower() in seen or path.lower().endswith(('.fixups', '.datatype')):
                raise ValueError('duplicate or reserved PVF path: ' + path)
            seen.add(path.lower())
            start, size = row['offset'], row['size']
            if start < 0 or size < 0 or size > 64 * 1024 * 1024 or start + size > blob_size:
                raise ValueError('PVF bounds: ' + path)
            stream.seek(start)
            data = stream.read(size)
            if sha(data) != row['sha256']:
                raise ValueError('PVF checksum mismatch: ' + path)
            validate_creation_count(row, data)
            typ = row.get('DataType', 1)
            fixups = row.get('PoolFixups') or []
            if typ not in (1, 3) or (typ == 1 and (size % 5 or (size == 0 and not path.endswith('.ani.als')))):
                raise ValueError('PVF data type/alignment: ' + path)
            if typ == 3 and (not size or size % 2 or fixups):
                raise ValueError('PVF UTF-16 body: ' + path)
            if typ == 3 and path.lower().endswith('.str'):
                validate_native_str(path, data)
            offsets = set()
            for fx in fixups:
                offset = fx['Offset']
                if offset < 1 or offset + 4 > size or offset % 5 != 1 or offset in offsets or not fx['Text'] or data[offset-1] not in (3, 6, 8):
                    raise ValueError('PVF fixup: ' + path)
                offsets.add(offset)
            report['data_types'][str(typ)] = report['data_types'].get(str(typ), 0) + 1
            report['fixups'] += len(fixups)
            z.writestr('pvf/' + path, data)
            if typ != 1:
                z.writestr('pvf/' + path + '.datatype', str(typ) + '\n')
            if fixups:
                z.writestr('pvf/' + path + '.fixups', ''.join(str(fx['Offset']) + '\t' + escape_fixup(fx['Text']) + '\n' for fx in fixups))
        for target, source, digest, size, kind in resource_sources:
            z.write(source, 'client/' + target)
        z.writestr('mod.json', json.dumps(manifest, ensure_ascii=False, indent=2) + '\n')
        z.writestr('client/.115us-mods/FemaleInfighter115.dll', dll_data)
        z.write(HERE / 'README.md', 'README.md')
        z.writestr('INTEGRATION-STATUS.json', json.dumps(report, ensure_ascii=False, indent=2) + '\n')
    report['archive'] = str(archive.resolve())
    report['archive_sha256'] = file_sha(archive)
    report['archive_size'] = archive.stat().st_size
    archive.with_suffix('.build.json').write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', 'utf-8')
    print(json.dumps({k: v for k, v in report.items() if k not in ('unmerged_common_paths', 'resources')}, ensure_ascii=False, indent=2))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bundle', type=Path)
    parser.add_argument('--resource-manifest', type=Path, action='append', default=[])
    parser.add_argument('--new-resources', type=Path)
    parser.add_argument('--version', default='0.2.0-offline-candidate')
    parser.add_argument('--output', type=Path)
    args = parser.parse_args()
    data = DLL.read_bytes()
    digest = hashlib.sha256(data).hexdigest()
    manifest = {
        "schema": 2,
        "id": "qol.female-infighter-115",
        "version": VERSION,
        "name": "女蓝拳 115US 原生插件候选",
        "author": "DFO 115us",
        "description": "通过 qol.client-host 加载的 x64 /MT 插件候选；当前只交付已验证 DLL，完整 PVF 职业包仍在取证。",
        "permissions": ["client.file.write"],
        "requires": ["qol.client-host"],
        "layers": {"client": {"ops": [{
            "kind": "file.add",
            "target": ".115us-mods/FemaleInfighter115.dll",
            "source": "client/.115us-mods/FemaleInfighter115.dll",
            "size": len(data),
            "sha256": digest,
            "note": "插件日志和状态写入 .115us-mods；卸载逐字节删除此新增文件。",
        }]}},
    }
    archive = args.output or DIST / f"female-infighter-115-{args.version if args.bundle else VERSION}.zip"
    workspace = next(p for p in HERE.parents if p.name == '115US')
    for path in [archive, args.bundle, args.new_resources, *args.resource_manifest]:
        if path is not None:
            path.resolve().relative_to(workspace)
    if args.bundle:
        build_tree(args, archive, manifest, data)
        return
    with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as z:
        z.writestr("mod.json", json.dumps(manifest, ensure_ascii=False, indent=2) + "\n")
        z.writestr("client/.115us-mods/FemaleInfighter115.dll", data)
        z.write(HERE / "README.md", "README.md")
    print(f"DLL: {len(data)} bytes, SHA256 {digest}")
    print(f"Package: {archive} ({archive.stat().st_size} bytes)")


if __name__ == "__main__":
    main()
