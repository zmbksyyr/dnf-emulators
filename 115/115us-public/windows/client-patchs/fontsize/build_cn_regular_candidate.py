"""Stage the exact CN regular fallback font and matching localization records.

Reads the client and reference font only. Creates a new candidate directory and
backup under user-selected workspace paths; never installs into the client.
"""
import argparse
import hashlib
import json
from pathlib import Path
import struct
import zipfile


def sha(data):
    return hashlib.sha256(data).hexdigest()


def weight(data):
    count = struct.unpack_from('>H', data, 4)[0]
    for i in range(count):
        tag, _, offset, size = struct.unpack_from('>4sIII', data, 12 + i * 16)
        if tag == b'OS/2' and size >= 6:
            return struct.unpack_from('>H', data, offset + 4)[0]
    raise ValueError('Missing OS/2 weight')


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--client', type=Path, required=True)
    p.add_argument('--cn-font', type=Path, required=True)
    p.add_argument('--output', type=Path, required=True)
    p.add_argument('--backup', type=Path, required=True)
    a = p.parse_args()
    for output in (a.output, a.backup):
        if output.exists() or output.resolve().is_relative_to(a.client.resolve()):
            raise ValueError('Output must be a new directory outside the client')
    name = 'NotoSansCJKsc-Regular.otf'
    runtime = '.launcher-mods/localization/'
    targets = ['Fonts/' + name, runtime + 'fonts/' + name,
               runtime + 'fonts.json', runtime + 'fonts-state.json']
    original = {key: (a.client / key).read_bytes() for key in targets}
    cn = a.cn_font.read_bytes()
    # Actual reference shipped with this machine's CN client, not a substitute.
    if sha(cn) != '5a0b5b75e4fe003e0e65b8392442349f68ff23015dc8dbe4bb6430b80d711eba' or weight(cn) != 400:
        raise ValueError('Reference is not the inspected CN regular font')
    manifest = json.loads(original[targets[2]])
    state = json.loads(original[targets[3]])
    rows = [r for r in state if r['name'] == name]
    if len(rows) != 1 or rows[0]['installed'] != sha(original[targets[0]]):
        raise ValueError('Active font does not match managed state')
    if manifest[name] != sha(original[targets[1]]) or manifest[name] != rows[0]['installed']:
        raise ValueError('Managed cache is inconsistent')
    before_weight = weight(original[targets[0]])
    manifest[name] = sha(cn)
    rows[0]['installed'] = sha(cn)
    new = {targets[0]: cn, targets[1]: cn,
           targets[2]: json.dumps(manifest, ensure_ascii=False, indent=2).encode('utf-8'),
           targets[3]: json.dumps(state, ensure_ascii=False, indent=2).encode('utf-8')}
    ops = []
    for target in targets:
        backup = a.backup / target
        backup.parent.mkdir(parents=True, exist_ok=True)
        backup.write_bytes(original[target])
        output = a.output / '安装文件' / target
        output.parent.mkdir(parents=True, exist_ok=True)
        output.write_bytes(new[target])
        ops.append({'kind': 'file.replace', 'target': target, 'source': 'client/' + target,
                    'size': len(new[target]), 'sha256': sha(new[target])})
    mod = {'schema': 2, 'id': 'qol.cn-regular-font', 'version': '0.1.0-candidate',
           'name': '115CN原版中文常规字体候选', 'author': '本地整合',
           'description': '只调整中文回退字体，字节来自本机115CN；同步管理缓存和状态，保留原字体备份。',
           'permissions': ['client.file.write'], 'layers': {'client': {'ops': ops}}}
    with zipfile.ZipFile(a.output / 'cn-regular-font.mod.zip', 'w', zipfile.ZIP_DEFLATED) as z:
        z.writestr('mod.json', json.dumps(mod, ensure_ascii=False, indent=2))
        for target in targets:
            z.writestr('client/' + target, new[target])
    record = {'status': 'candidate-awaiting-visual-check', 'client': str(a.client),
              'reference': str(a.cn_font), 'reference_sha256': sha(cn),
              'weight_before': before_weight, 'weight_after': weight(cn),
              'backup': str(a.backup), 'targets': [dict(path=t, before=sha(original[t]),
              after=sha(new[t])) for t in targets],
              'limitations': ['System Tahoma digits are unchanged.',
                              'Re-preparing the bundled localization can restore bundled fonts.',
                              'No claim of exact CN panel parity without a visual check.']}
    (a.output / '修改记录.json').write_text(json.dumps(record, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps(record, ensure_ascii=False, indent=2))


if __name__ == '__main__':
    main()
