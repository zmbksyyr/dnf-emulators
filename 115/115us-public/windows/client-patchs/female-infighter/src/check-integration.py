"""Install and restore a candidate in a fresh workspace-only client copy."""
import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import shutil
import subprocess
import zipfile


def checksum(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    for name in ('source-client', 'source-inner', 'package', 'tool', 'output'):
        ap.add_argument('--' + name, type=Path, required=True)
    ap.add_argument('--expected-pvf-sha256', required=True)
    ap.add_argument('--expected-inner-sha256', required=True)
    ap.add_argument('--expected-host-sha256', required=True)
    args = ap.parse_args()
    workspace = next(p for p in Path(__file__).resolve().parents if p.name == '115US')
    for p in (args.source_client, args.source_inner, args.package, args.tool, args.output):
        p.resolve().relative_to(workspace)
    args.output.resolve().relative_to(workspace / 'temp')
    if args.output.exists():
        raise ValueError('output must be new')
    source = args.source_client.resolve()
    for path, expected in ((source / 'Script.pvf', args.expected_pvf_sha256),
                           (args.source_inner, args.expected_inner_sha256),
                           (source / 'ChineseLocalization.dll', args.expected_host_sha256)):
        if checksum(path) != expected.lower():
            raise ValueError('source identity mismatch: ' + str(path))
    args.output.mkdir(parents=True)
    client, root = args.output / 'client', args.output / 'root'
    client.mkdir()
    root.mkdir()
    with zipfile.ZipFile(args.package) as z:
        manifest = json.loads(z.read('mod.json'))
    targets = {'DFO.exe', 'sk.dat', 'Script.pvf', 'ChineseLocalization.dll'}
    additions = set()
    for op in manifest['layers']['client']['ops']:
        target = op['target']
        p = PurePosixPath(target)
        if p.is_absolute() or '..' in p.parts or ':' in target or '\\' in target:
            raise ValueError('unsafe target')
        if op['kind'] == 'file.replace':
            targets.add(target)
        else:
            additions.add(target)
    baseline = {}
    for target in sorted(targets):
        src, dst = source / target, client / target
        dst.parent.mkdir(parents=True, exist_ok=True)
        before = checksum(src)
        shutil.copyfile(src, dst)
        if checksum(src) != before or checksum(dst) != before:
            raise ValueError('copy/source changed: ' + target)
        baseline[target] = {'sha256': before, 'size': src.stat().st_size}
    inner = root / 'server/work/client-build/Script.inner.pvf'
    inner.parent.mkdir(parents=True)
    shutil.copyfile(args.source_inner, inner)
    host = client / 'ChineseLocalization.dll'
    host_package = args.output / 'existing-host-reference.zip'
    host_manifest = {
        'schema': 2, 'id': 'qol.client-host', 'version': '1.0.0-isolated-reference',
        'name': 'Isolated existing host reference', 'permissions': ['client.file.write'],
        'layers': {'client': {'ops': [{'kind': 'file.replace', 'target': host.name,
            'source': 'client/' + host.name, 'size': host.stat().st_size,
            'sha256': checksum(host)}]}},
    }
    with zipfile.ZipFile(host_package, 'x', zipfile.ZIP_DEFLATED) as z:
        z.writestr('mod.json', json.dumps(host_manifest))
        z.write(host, 'client/' + host.name)
    env = dict(os.environ, TEMP=str(args.output.resolve()), TMP=str(args.output.resolve()))
    def run(name, command, expected=0):
        with (args.output / (name + '.log')).open('wb') as log:
            result = subprocess.run([str(args.tool.resolve()), *command], stdout=log, stderr=subprocess.STDOUT, env=env)
        print(name, 'exit', result.returncode, flush=True)
        if result.returncode != expected:
            raise ValueError('command failed: ' + name)
    shared = ['--client', str(client.resolve()), '--root', str(root.resolve())]
    run('verify', ['verify', '--mod', str(args.package.resolve())])
    run('host-install', ['install', *shared, '--mod', str(host_package.resolve())])
    run('plan', ['plan', *shared, '--mod', str(args.package.resolve())])
    run('install', ['install', *shared, '--mod', str(args.package.resolve())])
    installed = {}
    for target in sorted(targets | additions):
        path = client / target
        installed[target] = {'sha256': checksum(path), 'size': path.stat().st_size}
    if installed['Script.pvf'] == baseline['Script.pvf']:
        raise ValueError('PVF was not installed')
    # Retain the installed PVF for an independent parser, before exact uninstall.
    shutil.copyfile(client / 'Script.pvf', args.output / 'installed.Script.pvf')
    run('uninstall', ['uninstall', *shared, '--id', manifest['id']])
    mismatches = [p for p in targets if checksum(client / p) != baseline[p]['sha256']]
    remaining = [p for p in additions if (client / p).exists()]
    source_changes = [p for p in targets if checksum(source / p) != baseline[p]['sha256']]
    report = {'status': 'pass' if not (mismatches or remaining or source_changes) else 'fail',
        'package_sha256': checksum(args.package), 'baseline': baseline, 'installed': installed,
        'restore_mismatches': mismatches, 'remaining_additions': remaining,
        'source_changes': source_changes, 'game_started': False,
        'host_dependency': 'exact existing host bytes, registered only in isolated client'}
    (args.output / 'result.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), 'utf-8')
    if report['status'] != 'pass':
        raise ValueError('restore/source verification failed')
    print('PASS: installed and restored every file; source unchanged', flush=True)


if __name__ == '__main__':
    main()
