"""只读盘点 GM 库，生成空白参考结构与本服字段对照。只接受 SQLite 文件。"""

import argparse
import hashlib
import json
import os
import re
import sqlite3
from collections import Counter
from contextlib import closing
from pathlib import Path
from tempfile import TemporaryDirectory


EMPTY_DB = "reference-empty.sqlite3"
REPORT = "表结构映射.md"
MANIFEST = "schema.json"


def read_schema(path):
    """已提交 WAL 也参与同一个只读事务。无侧文件时不让 SQLite 补建 WAL/SHM。"""
    path = path.resolve(strict=True)
    wal, shm, journal = (Path(str(path) + suffix) for suffix in ("-wal", "-shm", "-journal"))
    if journal.exists() or wal.exists() != shm.exists():
        raise ValueError(f"{path.name} 有回滚日志或不完整的 WAL 侧文件，请用正常关闭后的库重试")
    active = wal.exists()
    before = path.stat()
    uri = path.as_uri() + ("?mode=ro" if active else "?mode=ro&immutable=1")
    with closing(sqlite3.connect(uri, uri=True, timeout=3)) as db:
        db.execute("PRAGMA query_only=ON")
        db.execute("PRAGMA trusted_schema=OFF")
        db.execute("BEGIN")
        result = inspect_schema(db)
    if not active:
        after = path.stat()
        if (wal.exists() or shm.exists() or journal.exists() or not os.path.samestat(before, after)
                or (before.st_size, before.st_mtime_ns) != (after.st_size, after.st_mtime_ns)):
            raise ValueError(f"{path.name} 读取期间发生变化，请重试")
    return result


def inspect_schema(db):
    db.row_factory = sqlite3.Row
    objects = [dict(r) for r in db.execute("""
        SELECT type,name,tbl_name,sql FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*'
        ORDER BY CASE type WHEN 'table' THEN 1 WHEN 'index' THEN 2 WHEN 'view' THEN 3 ELSE 4 END, rowid
    """)]
    tables = {}
    for obj in objects:
        if obj["type"] != "table":
            continue
        if not re.match(r"CREATE\s+TABLE\s", obj["sql"], re.I):
            raise ValueError("不支持虚拟表或非标准建表定义")
        name = obj["name"]
        tables[name] = {
            "columns": [dict(row) for row in db.execute("SELECT * FROM pragma_table_xinfo(?)", (name,))],
            "foreign_keys": [dict(row) for row in db.execute("SELECT * FROM pragma_foreign_key_list(?)", (name,))],
            "indexes": [dict(row) for row in db.execute("SELECT * FROM pragma_index_list(?)", (name,))],
        }
    if not tables:
        raise ValueError("输入库不含业务表")
    schema = {"user_version": db.execute("PRAGMA user_version").fetchone()[0],
              "application_id": db.execute("PRAGMA application_id").fetchone()[0],
              "encoding": db.execute("PRAGMA encoding").fetchone()[0],
              "objects": objects, "tables": tables}
    encoded = json.dumps(schema, sort_keys=True, ensure_ascii=False).encode()
    return {**schema, "schema_sha256": hashlib.sha256(encoded).hexdigest()}


def ddl_only(action, name, arg, database, trigger):
    # CREATE TABLE 自建 sqlite_sequence 和唯一索引。禁止 SELECT、ATTACH、写业务表等。
    if database == "main" and (
        action in (sqlite3.SQLITE_CREATE_TABLE, sqlite3.SQLITE_CREATE_INDEX, sqlite3.SQLITE_CREATE_VIEW,
                   sqlite3.SQLITE_CREATE_TRIGGER, sqlite3.SQLITE_READ, sqlite3.SQLITE_REINDEX)
        or (name == "sqlite_master" and action in (sqlite3.SQLITE_INSERT, sqlite3.SQLITE_UPDATE))
    ):
        return sqlite3.SQLITE_OK
    if action == sqlite3.SQLITE_FUNCTION and arg in {"typeof", "length", "json_valid", "abs", "lower", "upper"}:
        return sqlite3.SQLITE_OK
    return sqlite3.SQLITE_DENY


def materialize(schema, destination):
    """仅在专用新目录重放单条 DDL，从不在输入连接上执行提取的 SQL。"""
    destination.touch(exist_ok=False)
    with closing(sqlite3.connect(destination, isolation_level=None)) as db:
        db.execute("PRAGMA trusted_schema=OFF")
        if schema["encoding"] not in ("UTF-8", "UTF-16le", "UTF-16be"):
            raise ValueError("无法复现源库编码")
        db.execute(f"PRAGMA encoding='{schema['encoding']}'")
        db.execute(f"PRAGMA user_version={int(schema['user_version'])}")
        db.execute(f"PRAGMA application_id={int(schema['application_id'])}")
        db.execute("BEGIN")
        db.set_authorizer(ddl_only)
        for obj in schema["objects"]:
            kind = obj["type"]
            if kind not in {"table", "index", "view", "trigger"} or not re.match(
                    rf"CREATE\s+(?:UNIQUE\s+)?{kind}\s", obj["sql"], re.I):
                raise ValueError("只允许普通表、索引、视图和触发器定义")
            db.execute(obj["sql"])
        # Python 3.10 用 None 无法关闭 authorizer。仅放行本次 COMMIT，随后关闭。
        db.set_authorizer(lambda action, *_: sqlite3.SQLITE_OK if action == sqlite3.SQLITE_TRANSACTION
                          else sqlite3.SQLITE_DENY)
        db.commit()
    if read_schema(destination) != schema:
        raise ValueError("重建库的定义、对象顺序、列、索引、外键或版本与源库不一致")
    with closing(sqlite3.connect(destination.as_uri() + "?mode=ro&immutable=1", uri=True)) as db:
        db.execute("PRAGMA trusted_schema=OFF")
        if db.execute("PRAGMA integrity_check").fetchall() != [("ok",)] or db.execute("PRAGMA foreign_key_check").fetchone():
            raise ValueError("预留库完整性或外键检查未通过")
        for name in schema["tables"]:
            quoted = name.replace('"', '""')
            if db.execute(f'SELECT 1 FROM "{quoted}" LIMIT 1').fetchone():
                raise ValueError("预留库存在业务记录")


# 下列是 S9A1 代码指向的语义候选。逐一验证双方列存在，不依据相似名字直接转数据。
GM = "GmWebService.cs"
PROFILE = "LocalGameplayProfile.cs"
ASSETS = "SqliteStateStore.LocalAssets.cs"
ACCOUNT = "local_entry_accounts"
ROLE = "local_entry_characters"
GAME = ROLE + ".gameplay_json"
ITEM = "local_item_assets"
WEAPON = "local_weapon_assets"
SHARED = "local_shared_material_assets"
MAP = {
    "account": ({"name": ACCOUNT + ".account"}, GM + " LoadAccounts，数字主键和认证材料不能照搬"),
    "character": ({"id": ROLE + ".id", "slot": ROLE + ".storage_slot", "name": ROLE + ".name",
                   "name_key": ROLE + ".name_key", "job": ROLE + ".job"}, GM + " LoadCharacters，账号关联需另行换算"),
    "native_progress": ({"level": ROLE + ".level", "experience": GAME + ".Progression.Experience"}, GM + " BuildProgress"),
    "native_position": ({"town_id": ROLE + ".town", "area_id": ROLE + ".area", "x": ROLE + ".x",
                         "y": ROLE + ".y", "direction": ROLE + ".direction"}, "SqliteSchemaMigrations.cs LocalBaseSql"),
    "native_previous_town": ({"town_id": ROLE + ".return_town", "area_id": ROLE + ".return_area",
                              "x": ROLE + ".return_x", "y": ROLE + ".return_y"}, "SqliteSchemaMigrations.cs ReturnFields"),
    "native_inventory": ({"gold": ROLE + ".gold"}, GM + " AdjustWallet，资产修订号需走本服事务"),
    "native_cash_wallet": ({"cash": ACCOUNT + ".cera"}, GM + " AdjustWallet，点券归账号"),
    "native_account_vault": ({"capacity": ACCOUNT + ".cargo_capacity", "money": ACCOUNT + ".cargo_gold"},
                             GM + " BuildCargoAsync"),
    "native_storage": ({"capacity": ROLE + ".personal_capacity_100"}, ASSETS + "，旧 personal_capacity 不再权威"),
    "native_item": ({"slot": ITEM + ".slot", "template": ITEM + ".template_json.TemplateId",
                     "durability": WEAPON + ".durability"}, GM + " BuildInventory，武器和通用物品分开保存"),
    "native_account_vault_item": ({"slot": ITEM + ".slot", "template": ITEM + ".template_json.TemplateId"},
                                  GM + " BuildCargoAsync，须按位置和账号选取"),
    "native_item_growth": ({"upgrade": ITEM + ".attributes_json", "forge": WEAPON + ".attributes_json"},
                           GM + " BuildCargoAsync，按物品种类复核属性及实例身份"),
    "native_crystal_warehouse": ({"slot": SHARED + ".slot", "amount": SHARED + ".count"}, ASSETS + "，共享材料按模板复核"),
    "native_soul_warehouse": ({"slot": SHARED + ".slot", "amount": SHARED + ".count"}, ASSETS + "，共享材料按模板复核"),
    "native_mail": ({"id": GAME + ".Mailbox.Mails[].MailId", "gold": GAME + ".Mailbox.Mails[].Gold",
                     "template": GAME + ".Mailbox.Mails[].Attachments"}, GM + " BuildMail，需核对多附件和领取状态"),
    "native_quests": ({"state_json": GAME + ".Quests"}, GM + " BuildQuests，区分进行中与已完成"),
    "native_skills": ({"state_json": GAME + ".Skills"}, PROFILE + "，复核技能页及点数"),
    "native_dungeon_fatigue": ({"used": GAME + ".Progression.Fatigue", "day": GAME + ".Progression.FatigueDay"},
                               GM + " BuildProgress，已用量由上限减余额计算"),
    "native_creature": ({"level": GAME + ".SpecialAssets.Items[].Pet.Level",
                         "satiety": GAME + ".SpecialAssets.Items[].Pet.Satiety",
                         "experience": GAME + ".SpecialAssets.Items[].Pet.Exp"}, "LocalSpecialAssets.cs LocalPetDetail"),
    "native_premium": ({"type": "local_account_premium.premium_type", "until_utc": "local_account_premium.expires_at"},
                       "SqliteStateStore.Premium.cs，类型集合与时间单位需复核"),
    "native_character_receipt": ({"request_key": "local_character_receipts.receipts_json"},
                                 "SqliteStateStore.ReceiptJson.cs，永久回执的幂等规则需独立核对"),
}
RESERVES = {
    "native_event_center_config": "活动中心文档与版本。需另接入配置解析和版本校验",
    "native_play_policy": "掉率、疲劳、入场策略。需核验每个玩法实际读取点",
    "native_skin_dynamic_template": "动态外观模板。需同时核对物品、仓库、邮件上的触发器",
}


def fields(table):
    return [column["name"] for column in table["columns"]]


def compare(reference, local):
    rows = []
    for name, table in sorted(reference["tables"].items()):
        mapping, evidence = {}, "未确认本服存储位置，需核验业务代码和操作差异"
        status = "待核实"
        if name in local["tables"]:
            other = local["tables"][name]
            if other == table and [o for o in reference["objects"] if o["tbl_name"] == name] == [
                    o for o in local["objects"] if o["tbl_name"] == name]:
                status, evidence = "可复用", "同名表结构、索引与触发器一致，业务语义仍需核实"
                mapping = {col: f"{name}.{col}" for col in fields(table)}
            else:
                evidence = "同名结构存在差异，请逐列核实"
        elif name in MAP:
            candidates, reason = MAP[name]
            for source, target in candidates.items():
                owner, column = target.split(".")[:2]
                if source in fields(table) and owner in local["tables"] and column in fields(local["tables"][owner]):
                    mapping[source] = target
            if len(mapping) == len(candidates):
                status, evidence = "可复用", reason
            else:
                evidence = "候选字段不齐，需重查 " + reason
        elif name in RESERVES and not table["foreign_keys"]:
            status, evidence = "新增预设", RESERVES[name]
        elif name.startswith("native_guild"):
            evidence = "LocalGuildFileStore.cs 将公会状态写入 guilds.json，须逐项核实覆盖范围"
        rows.append({"table": name, "status": status, "mapping": mapping, "evidence": evidence,
                     "unmapped": [c for c in fields(table) if c not in mapping]})
    return rows


def describe(schema):
    kinds = Counter(o["type"] for o in schema["objects"])
    columns = sum(len(t["columns"]) for t in schema["tables"].values())
    return (f"{kinds['table']} 张表，{columns} 列，{kinds['index']} 个显式索引，"
            f"{kinds['view']} 个视图，{kinds['trigger']} 个触发器")


def markdown(data):
    def cell(text):
        return str(text).replace("|", "&#124;").replace("<", "&lt;").replace("\n", " ").replace("\r", " ")

    lines = ["# GM 存储结构对照", "", "## 核对范围", ""]
    for key, label in (("reference", "参考服"), ("local", "本服"), ("accounts", "本服认证库")):
        if key in data:
            lines.append(f"- {label} {cell(data[key]['file'])}，{describe(data[key])}")
    counts = Counter(row["status"] for row in data["comparison"])
    common = data["reference"]["tables"].keys() & data["local"]["tables"].keys()
    lines += ["", f"参考服与本服游戏库有 {len(common)} 张同名表。按表统计，"
              f"可复用 {counts['可复用']}，新增预设 {counts['新增预设']}，待核实 {counts['待核实']}。",
              "", f"{EMPTY_DB} 仅保留参考服结构，已回读校验 DDL、索引、外键、完整性和空表。"
              "它含原表触发器，不参与本服运行。请勿替换玩家库或直接导入生产环境。",
              "", f"{MANIFEST} 收录原始建表定义、约束、列类型、默认值、索引、触发器和结构摘要。"
              "报告只读取结构，不查询玩家记录。两库分别取快照。",
              "", "## 按参考表核对", "", "可复用指已有候选存储位置，不能据此直接复制数值。"
              "箭头右侧前两段是已核对的表和列，后续 JSON 路径来自代码。"
              "新增预设指本轮仅在独立空库保留的配置表。其余表也保留完整定义。"
              "待核实项没有足够证据判定功能缺失。所有状态均不代表网页或游戏内验收通过。",
              "", "|参考表|判断|候选字段|未映射字段|依据或待核实项|", "|---|---|---|---|---|"]
    for row in data["comparison"]:
        pairs = "、".join(f"{src} → {dest}" for src, dest in row["mapping"].items())
        line = (row["table"], row["status"], pairs or "—", "、".join(row["unmapped"]) or "—", row["evidence"])
        lines.append("|" + "|".join(map(cell, line)) + "|")
    for key, label in (("local", "本服游戏库"), ("accounts", "本服认证库")):
        if key not in data:
            continue
        lines += ["", "## " + label, "", "|表名|字段|", "|---|---|"]
        for name, table in sorted(data[key]["tables"].items()):
            lines.append(f"|{cell(name)}|{cell('、'.join(fields(table)))}|")
    return "\n".join(lines) + "\n"


def generate(reference, local, out, accounts=None):
    if out.exists() or out.is_symlink():
        raise FileExistsError(f"请使用全新输出目录，拒绝覆盖 {out}")
    out = out.resolve()
    sources = {"reference": reference, "local": local}
    if accounts is not None:
        sources["accounts"] = accounts
    data = {}
    for key, path in sources.items():
        path = path.resolve(strict=True)
        if any(out.is_relative_to(Path(str(path) + suffix)) for suffix in ("-wal", "-shm", "-journal")):
            raise ValueError("输出不能占用输入库的日志或共享内存路径")
        data[key] = {**read_schema(path), "file": path.name}
    data["comparison"] = compare(data["reference"], data["local"])
    out.parent.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(dir=out.parent) as tmp:
        stage = Path(tmp) / "result"
        stage.mkdir()
        materialize({k: v for k, v in data["reference"].items() if k != "file"}, stage / EMPTY_DB)
        (stage / MANIFEST).write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        (stage / REPORT).write_text(markdown(data), encoding="utf-8")
        stage.rename(out)
    return data


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--reference", type=Path, required=True, help="参考服 players.sqlite3")
    parser.add_argument("--local", type=Path, required=True, help="本服 next-local.db")
    parser.add_argument("--accounts", type=Path, help="本服 accounts.db，仅列出结构")
    parser.add_argument("--out", type=Path, required=True, help="必须是尚不存在的新目录")
    options = parser.parse_args()
    try:
        result = generate(options.reference, options.local, options.out, options.accounts)
    except (OSError, ValueError, sqlite3.Error, sqlite3.Warning) as error:
        parser.error(str(error))
    print(f"参考服 {describe(result['reference'])}。已校验空库并生成对照 → {options.out}")
