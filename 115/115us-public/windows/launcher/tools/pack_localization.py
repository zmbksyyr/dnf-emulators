"""将独立汉化资产封装进启动器；普通源码构建直接使用仓库内资源包。"""
import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import struct
import zipfile

from export_localization import compatible_format, load_overrides, put_text
from pack_localization_images import build_inventory_image


ROOT = Path(__file__).resolve().parents[1]
ASSETS = ROOT / 'internal/modtool/assets'
INPUTS = ('native/localization/overrides.json', 'native/localization/localization.cpp',
          'native/localization/host.cpp', 'native/localization/professions.json',
          'tools/export_localization.py', 'tools/pack_localization_fonts.py', 'tools/font-OFL.txt',
          'tools/pack_localization_images.py')
REQUIRED = ('localization.dll', 'localization-host.exe', 'zh-CN.dloc', 'ui.dloc', 'fonts.json')
IMAGES = ('images/inventory-original.img', 'images/inventory-zh.img')


def sha(data):
    return hashlib.sha256(data).hexdigest()


def rewrite_dictionary(data, overrides, ui=False):
    """只修改已知编号的译文，保留原文、原版哈希、域和缺失键标记。"""
    source, output = io.BytesIO(data), io.BytesIO()

    def number():
        return struct.unpack('<I', source.read(4))[0]

    def text():
        return source.read(number() * 2).decode('utf-16-le')

    header = source.read(40)
    if header[:8] != (b'DFOUI001' if ui else b'DFOLOC02'):
        raise ValueError('词典版本不支持')
    output.write(header)
    if not ui:
        count = number()
        output.write(struct.pack('<I', count))
        for _ in range(count):
            output.write(struct.pack('<I', number()))
            put_text(output, text())
    count = number()
    output.write(struct.pack('<I', count))
    remaining = {(domain, key) for domain, rows in overrides.items()
                 if (domain == 'dstr') == ui for key in rows}
    for _ in range(count):
        identifier = number()
        output.write(struct.pack('<I', identifier))
        if ui:
            domain, key = 'dstr', str(identifier)
        else:
            domain, key = str(identifier), text()
            put_text(output, key)
            output.write(struct.pack('<I', number()))
        before, after = text(), text()
        replacement = overrides.get(domain, {}).get(key, after)
        if not compatible_format(before, replacement):
            raise ValueError(f'人工译文格式不兼容：{domain}:{key}')
        remaining.discard((domain, key))
        put_text(output, before)
        put_text(output, replacement)
    if source.read(1) or remaining:
        raise ValueError(f'词典尾部异常或修正键未导出：{sorted(remaining)}')
    return output.getvalue()


def chunks(name, data):
    if not name.startswith('fonts/'):
        yield data
        return
    # 字体仅名称和少数表不同；按原始表边界去重，重组后必须逐字节一致。
    if data[:4] not in (b'\x00\x01\x00\x00', b'OTTO'):
        raise ValueError('字体格式不支持：' + name)
    count = struct.unpack_from('>H', data, 4)[0]
    end = 12 + count * 16
    boundaries = {0, end, len(data)}
    for index in range(count):
        offset, size = struct.unpack_from('>II', data, 20 + index * 16)
        if offset < end or offset + size > len(data):
            raise ValueError('字体表越界：' + name)
        boundaries.update((offset, offset + size))
    positions = sorted(boundaries)
    for start, stop in zip(positions, positions[1:]):
        yield data[start:stop]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', type=Path, help='首次导入已校验的独立汉化目录；省略则复用仓库资源包')
    parser.add_argument('--native-dir', type=Path, help='本次重新编译的 DLL 与宿主目录')
    parser.add_argument('--font-assets', type=Path, help='只更新字体：包含 fonts.json 和 fonts/ 的已校验目录')
    parser.add_argument('--ui-dictionary', type=Path, help='补齐新界面编号时，导入重新导出的 ui.dloc')
    parser.add_argument('--inventory-img', type=Path, help='首次导入英文原版 windowcommon.img；后续复用内置原图')
    args = parser.parse_args()
    overrides = load_overrides(ROOT / INPUTS[0])
    archive = None
    if args.source:
        def read(name):
            return (args.source / name).read_bytes()
    else:
        manifest = json.loads((ASSETS / 'manifest.json').read_text(encoding='utf-8'))
        if not args.native_dir:
            for name in INPUTS[1:3]:
                if manifest['inputs'].get(name) != sha((ROOT / name).read_bytes()):
                    raise ValueError('原生组件源码已变化，请先重新编译并指定 --native-dir：' + name)
        records = {row['path']: row for row in manifest['files']}
        archive = zipfile.ZipFile(ASSETS / 'bundle.zip')

        def read(name):
            row = records[name]
            data = b''.join(archive.read('objects/' + part) for part in row['parts'])
            if len(data) != row['size'] or sha(data) != row['sha256']:
                raise ValueError('已有资源损坏：' + name)
            return data

    updated_ui = None
    if args.ui_dictionary:
        updated_ui = args.ui_dictionary.read_bytes()
        if updated_ui[:40] != read('ui.dloc')[:40]:
            raise ValueError('新界面词典与已有资源的格式或原版绑定不一致')

    if args.font_assets or updated_ui is not None:
        read_existing = read

        def read(name):
            if name == 'ui.dloc' and updated_ui is not None:
                return updated_ui
            if args.font_assets and (name == 'fonts.json' or name.startswith('fonts/')):
                return (args.font_assets / name).read_bytes()
            return read_existing(name)

    fonts = json.loads(read('fonts.json'))
    if len(fonts) != 16 or any(Path(name).name != name or '/' in name or '\\' in name
                               or ':' in name for name in fonts):
        raise ValueError('字体清单无效')
    original_image = args.inventory_img.read_bytes() if args.inventory_img else read(IMAGES[0])
    images = {IMAGES[0]: original_image,
              IMAGES[1]: build_inventory_image(original_image, read('fonts/NotoSansCJKsc-Regular.otf'))}
    ASSETS.mkdir(parents=True, exist_ok=True)
    stage = ASSETS / 'bundle.zip.part'
    result = {'schema': 1, 'inputs': {name: sha((ROOT / name).read_bytes()) for name in INPUTS},
              'client': {}, 'files': []}
    seen = set()
    try:
        with zipfile.ZipFile(stage, 'w', compression=zipfile.ZIP_DEFLATED, compresslevel=9) as packed:
            for name in (*REQUIRED, *IMAGES, *('fonts/' + name for name in sorted(fonts))):
                data = (images[name] if name in images else (args.native_dir / name).read_bytes()
                        if args.native_dir and name in REQUIRED[:2] else read(name))
                if name in ('zh-CN.dloc', 'ui.dloc'):
                    data = rewrite_dictionary(data, overrides, ui=name == 'ui.dloc')
                    result['client']['dstr.dat' if name == 'ui.dloc' else 'Script.pvf'] = data[8:40].hex()
                if name.startswith('fonts/') and sha(data) != fonts[name[6:]]:
                    raise ValueError('字体哈希不匹配：' + name)
                row = {'path': name, 'size': len(data), 'sha256': sha(data), 'parts': []}
                for part in chunks(name, data):
                    key = sha(part)
                    row['parts'].append(key)
                    if key not in seen:
                        # 固定时间，相同输入可重复生成相同资源包。
                        info = zipfile.ZipInfo('objects/' + key, date_time=(2026, 1, 1, 0, 0, 0))
                        info.compress_type = zipfile.ZIP_DEFLATED
                        packed.writestr(info, part, compresslevel=9)
                        seen.add(key)
                result['files'].append(row)
                print('已封装：' + name, flush=True)
        if archive:
            archive.close()
        # 回读完整文件，保证去重分块不会改变字体或其它资源的任何字节。
        with zipfile.ZipFile(stage) as packed:
            for row in result['files']:
                digest, size = hashlib.sha256(), 0
                for part in row['parts']:
                    with packed.open('objects/' + part) as source:
                        while block := source.read(1 << 20):
                            digest.update(block)
                            size += len(block)
                if size != row['size'] or digest.hexdigest() != row['sha256']:
                    raise ValueError('资源包回读校验失败：' + row['path'])
        with stage.open('rb') as source:
            result['bundle_sha256'] = hashlib.file_digest(source, 'sha256').hexdigest()
        os.replace(stage, ASSETS / 'bundle.zip')
        metadata = ASSETS / 'manifest.json.part'
        metadata.write_text(json.dumps(result, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
        os.replace(metadata, ASSETS / 'manifest.json')
        print(f'汉化资源已封装：{len(result["files"])} 个文件，{len(seen)} 个独立数据块，'
              f'{(ASSETS / "bundle.zip").stat().st_size / (1 << 20):.1f} MB')
    finally:
        if archive:
            archive.close()
        stage.unlink(missing_ok=True)


if __name__ == '__main__':
    main()
