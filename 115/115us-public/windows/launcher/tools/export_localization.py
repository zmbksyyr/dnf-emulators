"""从配套英文资源和译文来源导出独立词典；只读 PVF，不生成汉化归档。"""
import argparse
import collections
import hashlib
import importlib.util
import os
from pathlib import Path
import re
import struct
import shutil
import json


FORMAT = re.compile(r'%(?:\d+\$)?[-+#0]*(?:\d+|\*)?(?:\.(?:\d*|\*))?(?:I64|I32|ll|hh|[hlLwztj])?[diuoxXfFeEgGaAcCsSpn]')
HAN = re.compile('[\u3400-\u9fff]')
BAD = re.compile('[\ufffd\uac00-\ud7a3\u1100-\u11ff\u3130-\u318f]')


def load_overrides(path):
    if not path:
        return {}
    result = json.loads(path.read_text(encoding='utf-8'))
    profile_name = result.pop('_professions', None)
    if not profile_name:
        return result
    if Path(profile_name).name != profile_name or '/' in profile_name or '\\' in profile_name:
        raise ValueError('职业校对文件必须位于同一目录')
    profiles = json.loads((path.parent / profile_name).read_text(encoding='utf-8'))
    if profiles.get('version') != 1:
        raise ValueError('职业校对表版本不支持')
    generated, jobs = {}, set()

    def add(suffix, text, flat=None, prefixes=(101031000, 501031000)):
        for prefix in prefixes:
            if prefix not in (101031000, 501031000):
                raise ValueError('职业界面编号系列无效')
            value = flat if prefix == 501031000 and flat is not None else text
            key = str(prefix + suffix)
            if key in generated or not value or BAD.search(value):
                raise ValueError('职业译文重复或无效：' + key)
            generated[key] = value

    def intro(suffix, text, prefixes):
        if not 701 <= suffix <= 802 or not text or len(text) > 40:
            raise ValueError('职业简介编号或长度异常')
        # 名称面板只留两行；先在标点处分行，避免沿用英文半句断行。
        split = text.find('，') + 1
        if not 5 <= split <= 20 or len(text) - split > 20:
            split = min(20, len(text))
        # 这里直接供界面绘制；新增换行必须是真实 LF，不能依赖原文触发转义解码。
        wrapped = text if len(text) <= 20 else text[:split] + '\n' + text[split:]
        add(suffix, wrapped, text, prefixes)

    for group in profiles['groups']:
        job = group['job']
        if job in jobs or job not in range(17):
            raise ValueError('职业大类编号重复或无效')
        jobs.add(job)
        prefixes = group.get('prefixes', [101031000, 501031000])
        label, description, listing, line_break, name, official, summary = group['base']
        if label != 101 + job * 21 or not 31 <= listing <= 47 or not official:
            raise ValueError('职业大类文本编号异常')
        add(label, name, prefixes=prefixes)
        intro(description, summary, prefixes)
        names = []
        for index, row in enumerate(group['rows']):
            branch_label, branch_description, official, stages, summary = row
            if branch_label != label + index + 1 or len(stages) != 4 or not official:
                raise ValueError('职业分支或觉醒文本编号异常')
            for stage, title in enumerate(stages):
                add(branch_label + stage * 5, title, prefixes=prefixes)
            intro(branch_description, summary, prefixes)
            names.append(stages[0])
        if not 1 <= len(names) <= 5 or not 1 <= line_break <= len(names):
            raise ValueError('职业转职列表无效')
        first, rest = names[:line_break], names[line_break:]
        text = ' / '.join(first) + ('\n' + ' / '.join(rest) if rest else '')
        add(listing, text, '\n转职：' + '、'.join(names))
    if len(jobs) != 17 or sum(len(g['rows']) for g in profiles['groups']) != 69:
        raise ValueError('职业校对范围不完整')
    for suffix, text in {1: '操作难度：入门', 2: '操作难度：中等', 3: '操作难度：高',
                         4: '输出', 5: '协同', 6: '辅助', 30: '支援'}.items():
        add(suffix, text)
    # 指定编号覆盖，不能按 Slayer、Savior 等同名英文做全局替换。
    result.setdefault('dstr', {}).update(generated)
    return result


def signature(text):
    return FORMAT.findall(text.replace('%%', ''))


def compatible_format(source, target):
    # 允许译文省略末尾参数；多余调用参数不会被消费。禁止新增或错位消费参数。
    source_args, target_args = signature(source), signature(target)
    return len(target_args) <= len(source_args) and target_args == source_args[:len(target_args)]


def repair_format(source, target):
    target = re.sub(r'%(I64|I32)\s+([diuoxX])', r'%\1\2', target)
    if compatible_format(source, target):
        return target
    source_args, target_args = signature(source), signature(target)
    if len(source_args) == len(target_args):
        # 同数量参数沿用英文客户端已确认的类型和宽度，不让汉化改坏 ABI。
        parts, offset, index = [], 0, 0
        for match in re.finditer(r'%%|' + FORMAT.pattern, target):
            if match.group() == '%%':
                continue
            parts.extend((target[offset:match.start()], source_args[index]))
            offset, index = match.end(), index + 1
        parts.append(target[offset:])
        return ''.join(parts)
    return None


def load_fallback(path):
    if not path:
        return {}
    result = {}
    with path.open('rb') as source:
        def number(): return struct.unpack('<I', source.read(4))[0]
        def text(): return source.read(number()*2).decode('utf-16-le')
        if source.read(8) != b'DFOLOC01':
            raise ValueError('回退词典版本不支持')
        source.read(32)
        for _ in range(number()): number(); text()
        for _ in range(number()):
            domain, key, before, after = number(), text(), text(), text()
            result[(domain, key)] = (before, after)
    return result


def table(archive, path):
    result = {}
    for line in archive.read(path).decode('utf-16-le').split('\n'):
        line = line.rstrip('\r')
        key, sep, value = line.lstrip('\ufeff').partition('>')
        if not sep or not key or key.startswith('//'):
            continue
        if key in result:
            raise ValueError('文本键重复：' + path + ':' + key)
        result[key] = value
    return result


def domains(archive):
    tokens = archive.tokens('list/n_string.lst')
    if len(tokens) % 2:
        raise ValueError('文本域索引长度异常')
    result = {}
    for i in range(0, len(tokens), 2):
        number, path = tokens[i][1], tokens[i + 1][1].replace('\\', '/').lower()
        if not isinstance(number, int) or number < 0 or number in result:
            raise ValueError('文本域编号异常')
        if not path.startswith('string/') or not path.endswith('.uv.str'):
            raise ValueError('不支持的文本域路径：' + path)
        result[number] = path
    return result


def acceptable(source, target):
    if source == target or not HAN.search(target) or BAD.search(target) or '??' in target:
        return False
    if target.strip() in {'测试', '临时', '待定', '暂无'}:
        return False
    if '\0' in source or '\0' in target or '%I64 ' in target:
        return False
    # 不移植改坏格式参数、数值、控制转义或颜色标签的译文。
    if signature(source) != signature(target) or source.count('%%') != target.count('%%'):
        return False
    if re.findall(r'\d+(?:\.\d+)?', source) != re.findall(r'\d+(?:\.\d+)?', target):
        return False
    return re.findall(r'<[^<>]*>', source) == re.findall(r'<[^<>]*>', target)


def put_text(out, text):
    data = text.encode('utf-16-le')
    if len(data) > 2 << 20:
        raise ValueError('单条译文过长')
    out.write(struct.pack('<I', len(data) // 2))
    out.write(data)


def inspect(path):
    """读取完整交付词典，拒绝截断、重复键、无效域和非法 UTF-16。"""
    with path.open('rb') as source:
        def number():
            raw = source.read(4)
            if len(raw) != 4:
                raise ValueError('词典被截断')
            return struct.unpack('<I', raw)[0]

        def text():
            count = number()
            if count > 1 << 20:
                raise ValueError('词典字段过长')
            raw = source.read(count * 2)
            if len(raw) != count * 2:
                raise ValueError('词典字段被截断')
            value = raw.decode('utf-16-le')
            if '\0' in value:
                raise ValueError('词典字段包含空字符')
            return value

        magic = source.read(8)
        if magic not in (b'DFOLOC01', b'DFOLOC02'):
            raise ValueError('词典头无效')
        baseline = source.read(32).hex()
        count = number()
        if count > 4096:
            raise ValueError('词典域数量无效')
        domains = {}
        for _ in range(count):
            domain, path = number(), text()
            if domain in domains or domain > 0x7fffffff or path in domains.values():
                raise ValueError('词典域重复或编号无效')
            if not path.startswith('string/') or not path.endswith('.uv.str') or '..' in path:
                raise ValueError('词典域路径无效')
            domains[domain] = path
        count = number()
        if count > 5_000_000:
            raise ValueError('词典记录过多')
        keys = set()
        for _ in range(count):
            domain, key = number(), text()
            flags = number() if magic == b'DFOLOC02' else 0
            before, after = text(), text()
            identity = (domain, key)
            if domain not in domains or not key or identity in keys or flags > 1:
                raise ValueError('词典记录无效：' + str(identity))
            if magic == b'DFOLOC01' and not acceptable(before, after):
                raise ValueError('旧版词典译文不符合约束')
            if magic == b'DFOLOC02' and not compatible_format(before, after):
                raise ValueError('词典格式参数不兼容：' + str(identity))
            keys.add(identity)
        if source.read(1):
            raise ValueError('词典含额外数据')
    print(f'词典校验通过：{len(domains)} 个域，{count} 条译文，原版 SHA256：{baseline}')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--inspect', type=Path, help='只校验已有词典，不读取任何 PVF')
    parser.add_argument('--rebase', type=Path, help='文本域完全相同时，将已有词典绑定到当前原版')
    parser.add_argument('--reference', type=Path, help='已有词典对应的旧原版 PVF')
    parser.add_argument('--ui-reader', type=Path, help='已有 DSTR 解密模块路径')
    parser.add_argument('--ui-original', type=Path)
    parser.add_argument('--ui-translations', type=Path)
    parser.add_argument('--reader', type=Path, help='已有 repair_item_names.py 路径')
    parser.add_argument('--original', type=Path)
    parser.add_argument('--translations', type=Path)
    parser.add_argument('--client', type=Path)
    parser.add_argument('--output', type=Path)
    parser.add_argument('--audit', type=Path, help='只对照全部文本域并输出差异清单')
    parser.add_argument('--full', action='store_true', help='完整移植对照包，不以汉字、数字或普通尖括号筛除译文')
    parser.add_argument('--fallback', type=Path, help='已校对的旧词典，仅回退新包损坏条目')
    parser.add_argument('--overrides', type=Path, help='逐项校对的补充键及格式修复')
    parser.add_argument('--coverage', type=Path, help='输出逐域覆盖情况及尚未解决的条目')
    parser.add_argument('--pool-audit', type=Path, help='核对字符串池中的独立文本差异')
    parser.add_argument('--reviewed', type=Path, help='复用既有逐键校对结果，仅应用仍匹配旧错误文本的中文修复')
    args = parser.parse_args()
    if args.ui_original:
        if not all((args.ui_reader, args.ui_translations, args.output)):
            parser.error('界面词典导出需要 ui-reader、ui-translations、output')
        spec = importlib.util.spec_from_file_location('ui_reader', args.ui_reader)
        reader = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(reader)
        def ui_table(path):
            raw = reader.transform(reader.aes_layers(path.read_bytes()))
            if raw[:4] != b'SC01':
                raise ValueError('界面文本格式不支持')
            length = struct.unpack_from('<I', raw, 4)[0]
            result = {}
            for key, value in re.findall(rb'(?:^|\n)(\d+)>([^\r\n]*)', raw[8:8 + length]):
                # 旧工具用该编号填充加密文件尾部；它不是游戏显示文本。
                if key == b'999999999':
                    continue
                try:
                    value = value.decode('utf-8')
                except UnicodeDecodeError:
                    raise ValueError('界面文本编码损坏：' + key.decode('ascii'))
                key = int(key)
                if key in result:
                    raise ValueError('界面文本编号重复')
                result[key] = value
            return result
        original, translated = ui_table(args.ui_original), ui_table(args.ui_translations)
        translated[15141] = '觉'
        translated[36095] = 'SP'
        entries, issues = [], []
        overrides = load_overrides(args.overrides)
        for key, source in sorted(original.items()):
            target = overrides.get('dstr', {}).get(str(key), translated.get(key, source))
            if source == target:
                continue
            if args.full:
                repaired = repair_format(source, target)
                if repaired is None:
                    issues.append([key, source, target])
                    continue
                target = repaired
            elif not acceptable(source, target):
                continue
            entries.append((key, source, target))
        if args.coverage:
            args.coverage.write_text(json.dumps({'原版条数':len(original), '移植条数':len(entries), '待校对':issues},ensure_ascii=False,indent=2),encoding='utf-8')
        with args.ui_original.open('rb') as source:
            baseline = hashlib.file_digest(source, 'sha256').digest()
        stage = args.output.with_suffix(args.output.suffix + '.partial')
        with stage.open('xb') as output:
            output.write(b'DFOUI001' + baseline + struct.pack('<I', len(entries)))
            for key, source, target in entries:
                output.write(struct.pack('<I', key))
                put_text(output, source)
                put_text(output, target)
            output.flush()
            os.fsync(output.fileno())
        os.replace(stage, args.output)
        print(f'界面词典已导出：{len(entries)} 条，保留原始 dstr.dat。')
        return
    if args.inspect:
        inspect(args.inspect)
        return
    if args.rebase:
        if not all((args.reader, args.original, args.reference, args.client, args.output)):
            parser.error('重绑定需要 reader、original、reference、client、output')
        spec = importlib.util.spec_from_file_location('pvf_reader', args.reader)
        reader = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(reader)
        print('核对新旧原版的所有文本域…', flush=True)
        old = reader.Archive(args.reference, args.client)
        current = reader.Archive(args.original, args.client)
        index = domains(old)
        if index != domains(current):
            raise ValueError('文本域索引发生变化，不能直接重绑定')
        for domain, path in index.items():
            if old.read(path) != current.read(path):
                raise ValueError('文本域发生变化，必须逐条重导出：' + path)
        stage = args.output.with_suffix(args.output.suffix + '.partial')
        with args.rebase.open('rb') as source, stage.open('xb') as output:
            if source.read(8) != b'DFOLOC01' or source.read(32).hex() != old.source_sha256:
                raise ValueError('词典与参考原版不匹配')
            output.write(b'DFOLOC01' + bytes.fromhex(current.source_sha256))
            shutil.copyfileobj(source, output)
            output.flush()
            os.fsync(output.fileno())
        inspect(stage)
        os.replace(stage, args.output)
        print('所有文本域逐字节一致，已绑定当前原版；未改写任何 PVF。', flush=True)
        return
    if not all((args.reader, args.original, args.translations, args.client, args.output or args.audit or args.pool_audit)):
        parser.error('导出必须指定 reader、original、translations、client、output')
    spec = importlib.util.spec_from_file_location('pvf_reader', args.reader)
    reader = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(reader)
    print('读取英文原版资源…', flush=True)
    original = reader.Archive(args.original, args.client)
    source_hash = bytes.fromhex(original.source_sha256)
    source_domains = domains(original)
    print('读取译文来源（仅导出时使用）…', flush=True)
    translated = reader.Archive(args.translations, args.client)
    if source_domains != domains(translated):
        raise ValueError('原版和译文来源的文本域索引不一致，停止移植')
    print('新旧字符串池是否相同：', original.pools == translated.pools, flush=True)
    pool = original.pools[1]
    prefix = 'character_job_explain'.encode('utf-16-le')
    offset, references = 0, set()
    while True:
        offset = pool.find(prefix, offset)
        if offset < 0: break
        end = offset
        while pool[end:end+2] != b'\0\0': end += 2
        references.add(pool[offset:end].decode('utf-16-le'))
        offset += len(prefix)
    print('职业说明引用：', sorted(references), flush=True)
    if args.pool_audit:
        before, after = original.pools[1], translated.pools[1]
        if len(before) != len(after):
            raise ValueError('字符串池长度变化，需要按引用点对照')
        differences = {}
        covered = -1
        for block in range(0, len(before), 1 << 20):
            stop = min(block + (1 << 20), len(before))
            if before[block:stop] == after[block:stop]: continue
            for offset in range(block, stop, 2):
                if offset < covered or before[offset:offset+2] == after[offset:offset+2]: continue
                start = offset
                while start > 0 and before[start-2:start] != b'\0\0': start -= 2
                end = offset
                while before[end:end+2] != b'\0\0': end += 2
                target_end = start
                while after[target_end:target_end+2] != b'\0\0': target_end += 2
                differences[str(start | 1)] = [before[start:end].decode('utf-16-le'), after[start:target_end].decode('utf-16-le')]
                covered = max(end, target_end) + 2
        found = {}
        for number, path in source_domains.items():
            for key, value in table(translated, path).items():
                if 'character_job' in key or 'character_job_explain' in value:
                    found[str(number) + ':' + key] = value
        args.pool_audit.write_text(json.dumps({'差异':differences,'职业键':found},ensure_ascii=False,indent=2),encoding='utf-8')
        print('字符串池差异条数：',len(differences),'职业键：',len(found),flush=True)
        return
    if args.audit:
        audit = {'域': [], '问题样本': {}, '职业说明': {}}
        totals = collections.Counter()
        for number, path in sorted(source_domains.items()):
            before, after = table(original, path), table(translated, path)
            counts = collections.Counter()
            for key, target in after.items():
                source = before.get(key)
                if source == target:
                    counts['相同'] += 1
                    continue
                if source is None:
                    reason = '新增键'
                elif signature(source) != signature(target):
                    reason = '格式参数不同'
                elif re.findall(r'\d+(?:\.\d+)?', source) != re.findall(r'\d+(?:\.\d+)?', target):
                    reason = '数字不同'
                elif re.findall(r'<[^<>]*>', source) != re.findall(r'<[^<>]*>', target):
                    reason = '尖括号文本不同'
                elif not HAN.search(target):
                    reason = '没有汉字'
                elif BAD.search(target) or '??' in target:
                    reason = '含其他语言或坏字符'
                else:
                    reason = '可直接移植'
                counts[reason] += 1
                samples = audit['问题样本'].setdefault(reason, [])
                if len(samples) < 12:
                    samples.append([number, key, source, target])
                if 'character_job_explain' in key:
                    audit['职业说明'][key] = [source, target]
            audit['域'].append([number, path, len(before), len(after), dict(counts)])
            totals.update(counts)
            print(path, dict(counts), flush=True)
        audit['总计'] = dict(totals)
        args.audit.write_text(json.dumps(audit, ensure_ascii=False, indent=2), encoding='utf-8')
        print(dict(totals), flush=True)
        return
    args.output.parent.mkdir(parents=True, exist_ok=True)
    stage = args.output.with_suffix(args.output.suffix + '.partial')
    counts = collections.Counter()
    fallback = load_fallback(args.fallback)
    overrides = load_overrides(args.overrides)
    reviewed = json.loads(args.reviewed.read_text(encoding='utf-8')).get('entries', {}) if args.reviewed else {}
    coverage = {'来源':str(args.translations), '域':[], '待校对':[], '回退':[], '格式修复':[]}
    # 独立二进制协议：魔数、原版文件 SHA256、域表、记录数、UTF-16 记录。
    # 域 -1 保留给 DSTR；当前导出只包括已确认的 PVF 文本域。
    with stage.open('xb') as out:
        out.write((b'DFOLOC02' if args.full else b'DFOLOC01') + source_hash)
        out.write(struct.pack('<I', len(source_domains)))
        for number, path in sorted(source_domains.items()):
            out.write(struct.pack('<i', number))
            put_text(out, path)
        count_position = out.tell()
        out.write(struct.pack('<I', 0))
        for number, path in sorted(source_domains.items()):
            before, after = table(original, path), table(translated, path)
            if args.full:
                for key, change in reviewed.get(path, {}).get('changes', {}).items():
                    value = change.get('new', '')
                    if (after.get(key) == change.get('old') and HAN.search(value) and not BAD.search(value)
                            and compatible_format(before.get(key, ''), value)):
                        after[key] = value
                        counts['保留既有中文修复'] += 1
                after.update(overrides.get(str(number), {}))
            accepted = 0
            for key in (sorted(after) if args.full else before):
                source, target = before.get(key, ''), after.get(key, before.get(key, ''))
                if args.full:
                    if key in before and source == target:
                        continue
                    repaired = repair_format(source, target)
                    if repaired is None:
                        old = fallback.get((number,key))
                        if old and old[0] == source and compatible_format(source,old[1]):
                            repaired = old[1]
                            coverage['回退'].append([number,key])
                        else:
                            coverage['待校对'].append([number,key,source,target])
                            continue
                    if repaired != target:
                        coverage['格式修复'].append([number,key,target,repaired])
                    target = repaired
                elif not acceptable(source, target):
                    if source != target:
                        counts['未移植'] += 1
                    continue
                out.write(struct.pack('<i', number))
                put_text(out, key)
                if args.full:
                    out.write(struct.pack('<I', int(key not in before)))
                put_text(out, source)
                put_text(out, target)
                accepted += 1
            counts['已移植'] += accepted
            coverage['域'].append([number,path,len(before),len(after),accepted])
            print(f'{number}: {path}，移植 {accepted} 条', flush=True)
        out.seek(count_position)
        out.write(struct.pack('<I', counts['已移植']))
        out.flush()
        os.fsync(out.fileno())
    inspect(stage)
    os.replace(stage, args.output)
    print(dict(counts), flush=True)
    if args.coverage:
        args.coverage.write_text(json.dumps(coverage,ensure_ascii=False,indent=2),encoding='utf-8')
    with args.output.open('rb') as f:
        print('词典 SHA256：' + hashlib.file_digest(f, 'sha256').hexdigest())


if __name__ == '__main__':
    main()
