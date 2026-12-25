"""全服静态普查。只读工作树和已获取的 Git 引用，不启动服务。Python 3.10+。"""
from pathlib import Path
from collections import Counter, defaultdict
from subprocess import check_output
import csv
import re
import sys

import scan_tables

ROOT = Path(__file__).resolve().parents[2]
DOC = ROOT / 'Docs/全服差异普查-20261223'
OLD = ROOT / 'Docs/典藏版全系统清单-20261222'
BASE = '83c467bb'  # 旧 221 条清单的版本
PROGRAM = 'Server/src/Serve100.Host/Program.cs'
EXTRA = {
    'X01': ('婚姻、婚房与伴侣', '求婚、婚礼、婚戒成长、婚房属性与外观同步', 'Wedding,Marriage'),
    'X02': ('修炼道场', '切换角色，区分伤害报告和最高记录', 'TrainingRoom,TrainingCenter,TrainingGround,TrainingReport,PracticeRoom'),
    'X03': ('客户端显示与交互', '中文输入、宽屏、演出与位置，核对客户端画面', 'ClientEnhancement,ChatEnter,WideScreen'),
    'X04': ('帝国竞技场', '双角色切换、难度、结算与兑换，和再战魔界分开', 'ImperialArena,EmpireArena,ImperialColosseum'),
}
SUPPLEMENT = {
    'A13':'TitleBook,TitleQuest', 'A12':'NpcFavor', 'B02':'QuestQuestion',
    'C14':'Blacklist', 'C18':'AdventureShop', 'C19':'RaidSquad,BlackCrowElite',
    'C20':'AdventureExpedition', 'C21':'FateExchange,CommerceCatalog.Trading', 'D03':'MythConversion',
    'D08':'Disassembly', 'D18':'Runestone', 'E26':'EpicWish',
    'F21':'Premium,Privilege', 'H01':'PartyWorld.Trade', 'C04':'PlayerMail',
    'G02':'StoreWriteQueue', 'G03':'GmWeb', 'G01':'IgnoredRequestBudget'
}
# 扫描词用于回查异名，不自动作为入口或验收结论。
EXTRA_WORDS = {
    'X01':r'wedding|marriage|婚礼|婚房|婚戒|结婚|伴侣外观',
    'X02':r'Training(Room|Ground|Report|Center)|PracticeRoom|修炼道场|修练道场|伤害报告|沙袋',
    'X03':r'ChatEnter|WideScreen|输入法|宽屏',
    'X04':r'ImperialArena|EmpireArena|ImperialColosseum|帝国竞技场|tag tournament dungeon',
    'C13':r'GuildDungeon|GuildStorage|GuildHall|公会仓库|公会地下城|公会大厅|公会贡献|guild dungeon',
    'E22':r'operation hope dungeon',
    'A12':r'native_npc_favor|好感人物|每日来访',
    'A13':r'TitleQuest|称号任务',
    'E26':r'EpicWish|愿望单', 'H04':r'WiseDnfLife', 'F21':r'优享礼遇'
}


def read(path):
    with path.open(encoding='utf-8-sig', newline='') as f:
        return list(csv.DictReader(f, delimiter='\t'))


def write(name, fields, rows):
    with (DOC/name).open('w', encoding='utf-8-sig', newline='') as f:
        out = csv.writer(f, delimiter='\t', lineterminator='\n')
        out.writerow(fields.split())
        for row in rows:
            if len(row) != len(fields.split()):
                raise ValueError(row)
            out.writerow(row)


def git(*args):
    return check_output(['git','-c','core.quotepath=false',*args], cwd=ROOT, encoding='utf-8').strip()


def class_layer(f):
    p = Path(f)
    if f.startswith('Server/tests/'):
        return '测试'
    if not f.startswith('Server/src/'):
        return f.split('/')[0]
    if p.name.startswith(('Gm','LocalGm','SqliteStateStore.Gm')):
        return 'GM'
    if p.parts[2] == 'Serve100.Infrastructure':
        return p.parts[3] if len(p.parts)>4 else 'Infrastructure'
    return p.parts[2].removeprefix('Serve100.')


def index_tags(groups):
    prefixes = defaultdict(set)
    for code, row in groups.items():
        for word in (row['本地检索前缀']+','+SUPPLEMENT.get(code,'')).split(','):
            if word:
                prefixes[word.lower()].add(code)

    def match(f):
        name = Path(f).stem.lower().removeprefix('local')
        short = name.removeprefix('sqlitestatestore.').removeprefix('local')
        result = set()
        for part in (f.lower(), name, short):
            if part in (name, short):
                result.update(prefixes.get(part+'$', ()))
            for i in range(1,len(part)+1):
                result.update(prefixes.get(part[:i], ()))
        return sorted(result)
    return match


def source_index(match, aliases, dirty):
    paths = git('ls-files','-co','--exclude-standard','--','*.cs').splitlines()
    paths = sorted({p for p in paths if (ROOT/p).is_file() and not set(Path(p).parts)&{'obj','bin','artifacts','dist','Work'}})
    stripped = re.compile(r'//[^\n]*|/\*.*?\*/',re.S)
    typename = re.compile(r'\b(?:record(?:\s+(?:class|struct))?|class|enum|interface|struct)\s+([A-Z]\w*)')
    current = {}
    owners, tests = defaultdict(set), defaultdict(set)
    alias_hits = []
    words = {g:re.compile(v,re.I) for g,v in aliases.items()}
    # 多数专题只有字面量，先跳过没有命中的文件。
    literals = {g:pattern.lower().split('|') for g,pattern in aliases.items()
                if re.fullmatch(r'[\w|]+',pattern)}
    for f in paths:
        layer = class_layer(f)
        txt = (ROOT/f).read_text(encoding='utf-8-sig',errors='replace')
        text = stripped.sub(lambda m:'\n'*m.group().count('\n'),txt)
        names = sorted(set(typename.findall(text)))
        hits = {}
        folded=text.lower()
        for key, patt in words.items():
            if key in literals and not any(word in folded for word in literals[key]):
                continue
            m = patt.search(text)
            if m:
                hits[key] = (text.count('\n',0,m.start())+1,m.group())
        for code, (num, word) in hits.items():
            alias_hits.append([code,layer,f,num,word])
        if layer == '测试':
            for name in set(re.findall(r'\b[A-Z]\w+\b', text)):
                tests[name].add(f)
        else:
            for name in names:
                owners[name].add(f)
        current[f] = dict(layer=layer, tags=match(f), names=names, changed='本机改动' if f in dirty else '')
    program = (ROOT/PROGRAM).read_text(encoding='utf-8-sig').splitlines()
    route_refs = defaultdict(set)
    collecting = False
    for n, line in enumerate(program,1):
        if 'private static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> GameplayRoutes(' in line:
            collecting = True
        if collecting:
            for name in re.findall(r'\b[A-Z]\w*Module\b',line.split('//')[0]):
                route_refs[name].add(n)
            if line == '    }':
                collecting = False
    if not route_refs:
        raise ValueError('需更新 GameplayRoutes 定位规则')
    for f, info in current.items():
        testrefs, lines = set(),set()
        for name in info['names']:
            if info['layer']=='Host':
                lines.update(route_refs.get(name,()))
            if owners.get(name) == {f} and (len(name)>7 or name.startswith('Local')):
                testrefs.update(tests.get(name,()))
        info.update(tests=testrefs, lines=sorted(lines))
    write('07-异名回查.tsv','系统编码 层 路径 行号 命中词',sorted(alias_hits))
    return current, alias_hits


def branch_index(match, dirty):
    entries = []
    delta = defaultdict(set)
    refs = git('for-each-ref','--format=%(refname:short)','--no-merged=HEAD','refs/remotes/upstream').splitlines()
    for ref in sorted(refs):
        tip = git('rev-parse','--short=8',ref)
        ancestor = git('merge-base','HEAD',ref)
        names = git('diff','--name-only','--no-renames',ancestor,ref,'--','Server/src','Server/tests').splitlines()
        same = set(names) - set(git('diff','--name-only','--no-renames','HEAD',ref).splitlines())
        local = set(git('diff','--name-only','--no-renames',ancestor,'HEAD').splitlines())
        for f in names:
            if f in same:
                note='主线文件一致'
            elif f in local:
                note='两侧都改过'
            else:
                note='分支单侧变化'
            tags = match(f)
            if f not in same and f.startswith('Server/src/'):
                for tag in tags:
                    delta[tag].add(f)
            entries.append([ref,tip,ancestor[:8],note,'本机也在改' if f in dirty else '',','.join(tags),f])
        print(ref,tip,len(names),len(same))
    write('06-远端核重.tsv','远端分支 提交 共同基线 与HEAD对比 本机改动 系统编码 路径',entries)
    return entries, delta

def historical(rows, remote):
    """按 2026-12-20 文档的实际链接核对，文件变化不等于该需求已实现。"""
    raw = (ROOT/'Docs/成品服逐项核对-20261220.md').read_text(encoding='utf-8-sig').splitlines()
    changed = set(git('diff','--name-only',BASE).splitlines())
    different = {e[-1] for e in remote if e[3]!='主线文件一致'}
    result = []
    for line, s in enumerate(raw,1):
        if not re.match(r'^\| \d+ \|',s):
            continue
        id_, original, old, _, links = (part.strip() for part in s.strip('|').split('|',4))
        r = rows[len(result)]
        if id_!=r['原编号']:
            raise ValueError(s)
        paths = sorted(set(re.findall(r'\]\(\.\./([^#)]+)',links)))
        files = {f for f in paths if (ROOT/f).exists()}
        missing = set(paths)-files
        def joined(items):
            return ','.join(sorted(items))
        result.append([id_,r['系统编码'],r['首查侧'],r['核对动作'],old,line,original,
                       joined(files & changed),joined(files & different),joined(missing),joined(paths)])
    if len(result)!=len(rows) or len(rows)!=221:
        raise ValueError('旧编号与分流不符')
    write('04-历史链接回查.tsv','原编号 系统编码 首查侧 核对动作 旧状态 原文行号 历史原文 基线后有变化的旧链接 远端差异同文件 未找到的旧链接 原有文件',result)
    print('历史链接有变、远端同文件、未找到',*[sum(bool(row[i]) for row in result) for i in (7,8,9)])


def main():
    groups = {r['领域']:r for r in read(OLD/'49-系统工作清单.tsv')}
    for g,(title,check,prefix) in EXTRA.items():
        groups[g] = {'子系统':title,'验收动作':check,'本地检索前缀':prefix}
    aliases = {r['领域']:r['异名模式'] for r in read(OLD/'62-异名检索与命令复查.tsv')}
    for key, pattern in EXTRA_WORDS.items():
        aliases[key] = '|'.join(filter(None,[aliases.get(key),pattern]))
    match = index_tags(groups)
    dirty = set(git('ls-files','-mo','--exclude-standard','--','*.cs').splitlines())
    scan_tables.generate(ROOT,DOC/'05-原生表.tsv')
    tables = read(DOC/'05-原生表.tsv')
    history = read(DOC/'03-历史分流.tsv')
    release = read(DOC/'02-成品服行为.tsv')
    for r in release+history+tables:
        if set(r['系统编码'].split(','))-set(groups):
            raise ValueError(r)
    assert len(groups)==137 and len(release)==len({r['编号'] for r in release})==182
    current, alias_hits = source_index(match,aliases,dirty)
    remote, delta = branch_index(match,dirty)
    historical(history,remote)
    def join(lst):
        return ','.join(map(str,lst))
    changed = set(git('diff','--name-only','eb964151').splitlines())
    filelist = []
    for f,o in current.items():
        if o['layer']=='测试':
            continue
        filelist.append([join(o['tags']),o['layer'],f,o['changed'],'有变' if f in changed else '',
                         join(o['lines']),len(o['tests']),join(sorted(o['tests'])[:4])])
    write('09-源码索引.tsv','系统编码 层 路径 工作区 相对旧索引基线 主机组装行号 测试引用文件数 测试引用样例',filelist)
    def linked(items, code, key):
        return [r[key] for r in items if code in r['系统编码'].split(',')]
    summary=[]
    for code,g in groups.items():
        files=[f for f,o in current.items() if code in o['tags'] and o['layer']!='测试']
        tests=set().union(*(current[f]['tests'] for f in files))
        routes=sorted({n for f in files for n in current[f]['lines']})
        terms=[r for r in alias_hits if r[0]==code and r[1] not in ('测试','GM') and r[2].startswith('Server/src/')]
        app=[f for f in files if f.startswith('Server/src/') and current[f]['layer']!='GM']
        if routes:
            kind='主机组装可定位'
        elif app:
            kind='有服务端文件'
        elif terms:
            kind='仅定位到异名'
        elif files:
            kind='管理或配套文件'
        elif code in delta:
            kind='仅远端文件命中'
        else:
            kind='需另查入口'
        rel=linked(release,code,'编号')
        hist=linked(history,code,'原编号')
        schema=linked(tables,code,'表名')
        summary.append([code,g['子系统'],kind,g['验收动作'],len(rel),len(hist),len(schema),len(app),
                        len(tests),join(routes),len(delta[code]),join(rel),join(hist),join(schema),
                        join(Path(f).name for f in sorted(app,key=lambda f:(not current[f]['lines'],f))[:4]),
                        join(Path(f).name for f in sorted(tests)[:3]),
                        join(Path(f).name for f in sorted(delta[code])[:4]),join(sorted(set(files) & dirty))])
    write('01-系统清单.tsv',
          '系统编码 系统 定位结果 验收动作 成品条目数 历史条目数 表数 服务端文件数 测试引用文件数 主机组装行号 远端差异文件数 成品编号 历史编号 表名 服务端文件样例 测试引用样例 远端差异样例 本地在改',summary)
    print(git('rev-parse','--short=8','HEAD'),Counter(x[2] for x in summary))
    print('仅为定位线索',[(x[0],x[1]) for x in summary if x[2] in ('需另查入口','仅远端文件命中','仅定位到异名')])
    print('文件量',Counter(f.split('/')[1] if f.startswith('Server/') else 'tools' for f in current))
    print('表名回查',Counter(r['生产表名线索'] for r in tables))
    if len(sys.argv)>1:
        listing=Path(sys.argv[1]).read_text(encoding='utf-8-sig').splitlines()
        counts=Counter(line.split('::',1)[0] for line in listing if '::' in line)
        total=int(re.search(r'selected (\d+); suite full; LIST ONLY',listing[-1])[1])
        if sum(counts.values())!=total:
            raise ValueError('用例枚举不完整')
        catalog=[]
        for name,n in sorted(counts.items()):
            files=[f for f,o in current.items() if o['layer']=='测试' and name in o['names']]
            catalog.append([name,n,join(sorted({g for f in files for g in current[f]['tags']})),join(files)])
        write('10-测试组目录.tsv','组名 可选用例数 文件名候选系统 组定义文件',catalog)
        print('测试目录',len(counts),total)


if __name__=='__main__':
    main()
