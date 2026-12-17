"""用真实 Host 和私有临时快照回归离线存档转换。只输出统计，不打印角色名、凭证或存档内容。"""

import argparse
import hashlib
import json
import os
import re
import shutil
import sqlite3
import subprocess
import sys
import time
from contextlib import closing, contextmanager
from pathlib import Path
from tempfile import TemporaryDirectory
from uuid import UUID


def require(ok, message):
    if not ok:
        raise AssertionError(message)


def sha256(path):
    state = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1 << 20), b""):
            state.update(chunk)
    return state.hexdigest().upper()


def fingerprint(path):
    return {suffix: sha256(p) for suffix in ("", "-wal", "-journal")
            if (p := Path(str(path) + suffix)).is_file()}


@contextmanager
def readonly(path, *, wal=False):
    uri = path.as_uri() + ("?mode=ro" if wal else "?mode=ro&immutable=1")
    with closing(sqlite3.connect(uri, uri=True, timeout=5)) as db:
        db.row_factory = sqlite3.Row
        db.execute("PRAGMA query_only=ON")
        # Older SQLite releases reject even built-in json_valid in CHECK constraints
        # when trusted_schema is disabled. No user-defined SQL functions are loaded.
        if sqlite3.sqlite_version_info >= (3, 42):
            db.execute("PRAGMA trusted_schema=OFF")
        yield db


def snapshot(original, dest):
    """有活跃 WAL 时使用 SQLite 读事务。没有侧文件时不给 SQLite 创建它们的机会。"""
    wal, shm, journal = (Path(str(original) + suffix) for suffix in ("-wal", "-shm", "-journal"))
    active = wal.exists()
    require(not journal.exists() and active == shm.exists(), "输入库的 SQLite 侧文件不完整，请在正常停服后重试")
    stat = original.stat()
    deadline = time.monotonic() + 60

    def progress(*_):
        if time.monotonic() > deadline:
            raise TimeoutError("读取一致快照超时")

    with readonly(original, wal=active) as source, closing(sqlite3.connect(dest)) as target:
        source.execute("BEGIN")
        source.backup(target, pages=256, progress=progress)
        require(target.execute("PRAGMA journal_mode=DELETE").fetchone()[0] == "delete", "快照未合并 WAL")
    if not active:
        after = original.stat()
        require(not any(p.exists() for p in (wal, shm, journal)) and os.path.samestat(stat, after)
                and (stat.st_size, stat.st_mtime_ns) == (after.st_size, after.st_mtime_ns), "读取时原库发生变化，请重试")


def validate_file(path):
    with readonly(path) as db:
        require(db.execute("PRAGMA journal_mode").fetchone()[0] == "delete", "转换结果仍依赖日志文件")
        require([r[0] for r in db.execute("PRAGMA integrity_check")] == ["ok"], "SQLite 完整性检查失败")
        require(db.execute("PRAGMA foreign_key_check").fetchone() is None, "转换结果有无效外键")


def check_no_credentials(source, destination):
    with readonly(destination) as db:
        require([r[0] for r in db.execute("SELECT account FROM local_entry_accounts")] == ["local"],
                "导入生成了非本机账号")
        require(not db.execute("""SELECT 1 FROM sqlite_schema s,pragma_table_info(s.name) p
            WHERE s.type='table' AND (lower(s.name)='account' OR lower(p.name) IN
            ('salt','verifier','password','password_hash','password_salt'))""").fetchone(),
                "导入了成品账号认证结构")
    # Keep original credential values inside SQLite. Check for verbatim copies in
    # both the output file and the report, including bytes in free pages.
    for path in (destination, destination.parent / "report.json"):
        data = path.read_bytes()
        require(not source.execute("""SELECT 1 FROM account WHERE
            (length(salt)>=8 AND instr(?1,CAST(salt AS BLOB))>0) OR
            (length(verifier)>=8 AND instr(?1,CAST(verifier AS BLOB))>0)""", (data,)).fetchone(),
                "转换结果含有原始账号认证字节")


def native_rows(db):
    return {r["id"]: r for r in db.execute("""
        SELECT c.id,c.account_id,c.creation_id,c.name,c.slot,c.job,p.level,p.experience,i.gold,
               x.town_id AS town,x.area_id AS area,x.x,x.y,x.direction
        FROM character c LEFT JOIN native_progress p ON p.character_id=c.id
        LEFT JOIN native_inventory i ON i.character_id=c.id LEFT JOIN native_position x ON x.character_id=c.id""")}


def local_rows(db):
    return {r["id"]: r for r in db.execute("""
        SELECT id,storage_slot AS slot,name,job,level,gold,town,area,x,y,direction,gameplay_json FROM local_entry_characters""")}


def compare_roster(local, native, importing, warnings):
    mapping = {}
    remaps = {}
    for note in warnings:
        if match := re.search(r"角色 (\d+) → (\d+)", note):
            remaps[int(match[1])] = int(match[2])
    skipped_positions = 0
    for key, hero in local.items():
        profile = json.loads(hero["gameplay_json"])
        origin = profile.get("NativeOriginV1") or {}
        target = origin.get("CharacterId")
        if target in native and (native[target]["account_id"], native[target]["creation_id"]) == (
                origin.get("AccountId"), origin.get("CreationId")):
            pass
        elif importing:
            raise AssertionError("导入角色未保留可核对的来源身份")
        elif key in remaps:
            target = remaps[key]
        else:
            same = [k for k, n in native.items() if (n["name"], n["job"]) == (hero["name"], hero["job"])]
            require(len(same) == 1, "导出角色没有唯一对应记录或改名提示")
            target = same[0]
        require(target in native and target not in mapping.values(), "角色丢失或多对一覆盖")
        mapping[key] = target
        other = native[target]
        if importing:
            require(hero["slot"] == other["slot"], "导入后角色槽变化")
        require(hero["name"] == other["name"] or remaps.get(key) == target, "角色名称变化且无匹配记录")
        for field in ("job", "level", "gold"):
            require(hero[field] == other[field], f"角色字段不符 {field}")
        require(profile.get("Progression", {}).get("Experience", 0) == other["experience"], "角色经验不符")
        if not importing and hero["area"] > 255:
            require(any(w.startswith(f"角色 {target} ") and "未转换当前位置" in w for w in warnings),
                    "未转换区域且没有提示")
            skipped_positions += 1
        else:
            for field in ("town", "area", "x", "y", "direction"):
                require(hero[field] == other[field], f"角色位置不符 {field}")
    if importing:
        require(set(mapping.values()) == set(native), "导入前后角色集合不一致")
    return mapping, skipped_positions


def native_items(db):
    return {(r[0], r[1], r[2]): tuple(r[3:]) for r in db.execute("""
        SELECT i.character_id,i.list,i.slot,i.template,i.data,i.durability,d.expires_at
        FROM native_item i LEFT JOIN native_item_daily d ON d.scope=0 AND d.holder=i.character_id
            AND d.list=i.list AND d.slot=i.slot AND d.template=i.template AND d.data=i.data
        UNION ALL SELECT NULL,12,v.slot,v.template,v.data,v.durability,d.expires_at FROM native_account_vault_item v
            LEFT JOIN native_item_daily d ON d.scope=1 AND d.holder=v.account_id AND d.list=12
              AND d.slot=v.slot AND d.template=v.template AND d.data=v.data
        UNION ALL SELECT NULL,45,a.slot,a.template,a.amount,0,d.expires_at FROM native_account_common_item a
            LEFT JOIN native_item_daily d ON d.scope=2 AND d.holder=a.account_id AND d.list=45
              AND d.slot=a.slot AND d.template=a.template AND d.data=a.amount""")}


def compare_items(local, native, mapping, basis, warnings):
    old = native_items(basis) if basis is not None else {}
    actual = native_items(native)
    skipped = set()
    for note in warnings:
        match = re.match(r"物品 (\d+)（本服角色 (共享|\d+)，容器 (\d+)，槽 (\d+)）", note)
        if match and any(word in note for word in ("未写入", "未降级", "保留原物品")):
            owner = None if match[2] == "共享" else int(match[2])
            skipped.add((owner, int(match[3]), int(match[4]), int(match[1])))
    slots = set()
    equipment = checked = retained = timed = 0
    for owner, space, slot, tpl, count, attrs, weapon, quality, durability in local.execute("""
        SELECT character_id,location,slot,template_json,count,attributes_json,NULL,NULL,NULL FROM local_item_assets
        UNION ALL SELECT character_id,location,slot,NULL,1,attributes_json,template_id,quality_seed,durability
        FROM local_weapon_assets"""):
        values = json.loads(attrs) or {}
        if tpl is not None:
            template = json.loads(tpl)
            item, stack = template["TemplateId"], template["Kind"] == 2
            data = count if stack else values["QualitySeed"]
            wear = values["Durability"]
        else:
            item, stack, data, wear = weapon, False, quality, durability
        position = (None if owner is None else mapping[owner], space, slot)
        require(position not in slots, "普通物品槽位重复")
        slots.add(position)
        key = (owner, space, slot, item)
        if basis is not None and key in skipped:
            require(actual.get(position) == old.get(position), "警告保留的槽位被覆盖")
            skipped.remove(key)
            retained += 1
            continue
        deadline = values.get("ExpiresAt")
        require(actual.get(position) == (item, data, wear, deadline),
                f"容器 {space} 槽 {slot} 的模板、数量、品质、耐久或到期时间不符")
        checked += 1
        equipment += int(not stack)
        timed += int(deadline is not None)
    require(not skipped, "未能将物品警告对应到来源槽位")
    if basis is None:
        require(slots == set(actual), "导入丢失普通物品槽位")
    else:
        require(all(actual.get(k) == v for k, v in old.items() if k not in slots), "导出覆盖了未涉及的槽位")
        require(set(actual) <= slots | set(old), "导出产生了额外槽位")
    return dict(item_slots=checked, equipment_slots=equipment, timed_slots=timed, skipped_slots=retained)


def compare_quests(before, after, native_id, restored_id, exported, imported, counts):
    def completed(quests):
        return {key for key, value in quests["Cleared"].items() if value}

    done = completed(before)
    require(done == completed(after), "往返后已完成任务集合不符")
    counts["cleared_quests"] += len(done)
    counts["nonbinary_quest_flags_unverified"] += sum(v not in (0, 1) for v in before["Cleared"].values())
    require(after["Active"].keys() <= before["Active"].keys(), "往返后新增进行中任务")
    for key, quest in before["Active"].items():
        actual = after["Active"].get(key)
        omitted = (any(w.startswith(f"角色 {native_id} 任务 {key} 无法按") for w in exported)
                   or any(w.startswith(f"角色 {restored_id} 的活动任务 {key} 缺少") for w in imported))
        if omitted:
            require(actual is None, "报告跳过的任务仍被接取")
            counts["active_quests_unverified"] += 1
            continue
        require(actual is not None, "往返后进行中任务缺失且无对应警告")
        if (quest.get("Receipts") or quest.get("Answer") is not None or quest.get("NpcMet")
                or quest.get("UsedItemCount") or quest["ObjectiveHash"] != actual["ObjectiveHash"]):
            counts["active_quests_unverified"] += 1
            continue
        require(quest["Remaining"] == actual["Remaining"], "往返后任务目标计数不符")
        counts["active_quests_checked"] += 1


def compare_gameplay(source, restored, maps, warnings):
    # A name collision can rename a character, and both databases allocate their own IDs.
    require(maps["export"] == maps["repeat_export"], "重复导出改变了角色对应关系")
    inverse = {native: local for local, native in maps["local_roundtrip"].items()}
    exported, imported = warnings["repeat_export"], warnings["local_roundtrip"]
    with readonly(source) as original, readonly(restored) as result:
        before, after = local_rows(original), local_rows(result)
    counts = dict(characters=0, uninitialized_skipped=0, skills=0, sp_tp_characters=0,
                  other_skill_pages=0, duel_builds=0, duel_skills=0, quest_ticket_cooldowns=0,
                  hp_mp_characters=0, hp_mp_clamped=0, luck_characters=0, fatigue_characters=0,
                  fatigue_unverified=0, cleared_quests=0, nonbinary_quest_flags_unverified=0,
                  active_quests_checked=0, active_quests_unverified=0)
    for key, native_id in maps["repeat_export"].items():
        restored_id = inverse[native_id]
        old = json.loads(before[key]["gameplay_json"])
        new = json.loads(after[restored_id]["gameplay_json"])
        if not old.get("Initialized"):
            require(any(w.startswith(f"角色 {native_id} 玩法尚未初始化") for w in exported), "未初始化角色缺少提示")
            counts["uninitialized_skipped"] += 1
            continue
        require(new.get("Initialized"), "回读角色未初始化")
        counts["characters"] += 1
        a, b = old["Progression"], new["Progression"]
        require(all(a[k] == b[k] for k in ("Sp", "Tp", "GrowType")), "往返后 SP、TP 或转职不符")
        counts["sp_tp_characters"] += 1
        require(old["Skills"] == new["Skills"], "往返后技能、等级或槽位不符")
        counts["skills"] += len(old["Skills"])
        if old.get("SkillStyles") is not None:
            require(old["SkillStyles"] == new.get("SkillStyles"), "往返后技能页或备用配点不符")
            counts["other_skill_pages"] += 1
        duel = old.get("DuelSkills")
        require(duel == new.get("DuelSkills"), "往返后决斗技能配置不符")
        if duel is not None:
            counts["duel_builds"] += 1
            counts["duel_skills"] += len(duel["Skills"])
        cooldowns = old.get("QuestTicketCooldowns") or {}
        require(cooldowns == (new.get("QuestTicketCooldowns") or {}), "往返后任务券冷却不符")
        counts["quest_ticket_cooldowns"] += len(cooldowns)
        require(all(a.get(k, 0) == b.get(k, 0) for k in ("LuckPoints", "LuckPlayMinutes")), "往返后幸运值或时长不符")
        counts["luck_characters"] += 1
        if any(w.startswith(f"角色 {restored_id} 回转时 HP 或 MP 超过") for w in imported):
            require(all(b[k] <= a[k] for k in ("Hp", "Mp")) and any(b[k] < a[k] for k in ("Hp", "Mp")),
                    "HP/MP 上限调整与报告不符")
            counts["hp_mp_clamped"] += 1
        else:
            require(all(a[k] == b[k] for k in ("Hp", "Mp")), "往返后 HP/MP 不符")
            counts["hp_mp_characters"] += 1
        if (not a["FatigueDay"] or a["FatigueLimit"] != 156
                or any(w.startswith(f"角色 {native_id} 疲劳日期或用量超出") for w in exported)):
            counts["fatigue_unverified"] += 1
        else:
            require(all(a[k] == b[k] for k in ("FatigueDay", "FatigueLimit", "Fatigue")), "往返后疲劳不符")
            counts["fatigue_characters"] += 1
        compare_quests(old["Quests"], new["Quests"], native_id, restored_id, exported, imported, counts)
    return counts


def validate(direction, source, basis, output, report):
    incoming = direction == "import"
    native_path, local_path = (source, output) if incoming else (output, source)
    warnings = report["Warnings"]
    with readonly(native_path) as native, readonly(local_path) as local:
        n, rows = native_rows(native), local_rows(local)
        require(report["Characters"] == len(rows) > 0, "报告转换人数与来源不符")
        mapping, skipped = compare_roster(rows, n, incoming, warnings)
        wallet = local.execute("""SELECT cera,mileage FROM local_entry_accounts
            WHERE account IN (SELECT account FROM local_entry_characters)""").fetchall()
        cash = native.execute("""SELECT coalesce((SELECT cash FROM native_cash_wallet),0),
            coalesce((SELECT points FROM native_cash_points),0)""").fetchone()
        require(len(wallet) == 1 and tuple(wallet[0]) == tuple(cash), "账号点券或里程不符")
        if incoming:
            check_no_credentials(native, output)
            items = compare_items(local, native, mapping, None, warnings)
        else:
            with readonly(basis) as old:
                previous = native_rows(old)
                require(set(n) == set(previous) | set(mapping.values()), "导出新增或移除了未匹配角色")
                for key, row in previous.items():
                    require(all(n[key][field] == row[field] for field in ("slot", "name", "job", "creation_id")),
                            "导出改变原底库角色的身份")
                    if key not in mapping.values():
                        require(tuple(n[key]) == tuple(row), "导出改变了未匹配角色的位置或进度")
                native.execute("ATTACH DATABASE ? AS original", (basis.as_uri() + "?mode=ro&immutable=1",))
                require(not native.execute("SELECT * FROM original.account EXCEPT SELECT * FROM main.account").fetchone()
                        and not native.execute("SELECT * FROM main.account EXCEPT SELECT * FROM original.account").fetchone(),
                        "导出修改了底库账号认证记录")
                items = compare_items(local, native, mapping, old, warnings)
    return dict(characters=len(rows), native_total=len(n), positions=len(rows)-skipped, warnings=len(warnings), **items), mapping


def run(host, root, reference, local, temp):
    original = {p: fingerprint(p) for p in (reference, local)}
    ref, current = temp / "reference.sqlite3", temp / "local.db"
    snapshot(reference, ref)
    snapshot(local, current)
    protected = {p: fingerprint(p) for p in (ref, current)}
    # Expose only static PVF inputs to the converter, never the live server root.
    resources = temp / "Server" / "Data" / "Pvf"
    resources.mkdir(parents=True)
    for name in ("Script.pvf", "Client100Profile.json", "sk.dat"):
        shutil.copyfile(root / "Data" / "Pvf" / name, resources / name)
    server = resources.parents[1]
    builds = set()
    summary, maps, warnings = {}, {}, {}

    def convert(direction, source, basis, dest, *, reject=False):
        before = set(temp.iterdir())
        result = subprocess.run([host, "--convert-save", direction, source, basis, dest], cwd=temp,
                                capture_output=True, timeout=330, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        require(all(fingerprint(p) == sig for p, sig in protected.items()), "转换改写输入快照或先前输出")
        if reject:
            require(set(temp.iterdir()) == before, "失败后仍然发布结果或遗留暂存目录")
            require(result.returncode == 1 and b"StartupOrShutdownFailed" in result.stderr, "无效输入或覆盖请求未获明确拒绝")
            return
        require(result.returncode == 0, f"{dest.name} 转换失败，退出码 {result.returncode}")
        require(set(temp.iterdir()) == before | {dest}, "转换未正确发布或遗留暂存目录")
        name = "next-local.db" if direction == "import" else "players.sqlite3"
        path = dest / name
        require({p.name for p in dest.iterdir()} == {name, "report.json"}, "输出文件不完整或仍依赖侧文件")
        report = json.loads((dest / "report.json").read_text(encoding="utf-8-sig"))
        require(json.loads(result.stdout) == report, "命令行报告与落盘报告不同")
        expected = "service100 -> S9A1" if direction == "import" else "S9A1 -> service100"
        require(report["Direction"] == expected and report["FileName"] == name and report["SHA256"] == sha256(path),
                "报告方向、文件名或哈希不符")
        require(isinstance(report["Warnings"], list) and all(isinstance(w, str) for w in report["Warnings"]),
                "报告未包含可用的警告列表")
        builds.add(UUID(report["BuildId"]))
        require(len(builds) == 1 and next(iter(builds)).int != 0, "转换期间程序集身份变化")
        validate_file(path)
        summary[dest.name], maps[dest.name] = validate(direction, source, basis, path, report)
        warnings[dest.name] = report["Warnings"]
        for file in (path, dest / "report.json"):
            protected[file] = fingerprint(file)
        return path

    occupied = temp / "existing"
    occupied.mkdir()
    marker = occupied / "keep.txt"
    marker.write_bytes(b"preserve")
    invalid = temp / "not-a-save.db"
    with closing(sqlite3.connect(invalid)) as db:
        db.execute("CREATE TABLE not_a_save(id INTEGER PRIMARY KEY)")
    protected[invalid] = fingerprint(invalid)
    for mode, source, basis in (("import", ref, server), ("export", current, ref)):
        convert(mode, source, basis, source, reject=True)
        convert(mode, source, basis, occupied, reject=True)
        require(list(occupied.iterdir()) == [marker] and marker.read_bytes() == b"preserve", "已有目录被改动")
        convert(mode, invalid, basis, temp / "rejected", reject=True)
    convert("export", current, ref, ref, reject=True)
    imported = convert("import", ref, server, temp / "import")
    convert("export", imported, ref, temp / "reference_roundtrip")
    require(summary["reference_roundtrip"]["native_total"] == summary["import"]["native_total"], "成品往返后重复创建角色")
    exported = convert("export", current, ref, temp / "export")
    again = convert("export", current, exported, temp / "repeat_export")
    require(summary["repeat_export"]["native_total"] == summary["export"]["native_total"], "重复导出新增角色")
    restored = convert("import", again, server, temp / "local_roundtrip")
    gameplay = compare_gameplay(current, restored, maps, warnings)
    require(not (server / "runtime").exists(), "离线转换创建了服务器运行目录")
    return dict(result="PASS", build_id=str(next(iter(builds))), rejection_checks=7, conversions=summary,
                gameplay_roundtrip=gameplay,
                immutable_snapshots=True, original_db_and_wal_unchanged=all(fingerprint(p) == sig for p, sig in original.items()),
                unverified=["client_ui", "gameplay_effects", "custom_skill_commands", "quest_trigger_evidence",
                            "quest_daily_reset", "special_items", "equipment_modifiers"])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for flag in ("host", "root", "reference", "local"):
        parser.add_argument("--" + flag, type=Path, required=True)
    args = parser.parse_args()
    paths = [p.resolve(strict=True) for p in (args.host, args.root, args.reference, args.local)]
    with TemporaryDirectory(prefix="gm-roundtrip-") as directory:
        result = run(*paths, Path(directory).resolve())
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    try:
        main()
    except (AssertionError, OSError, sqlite3.Error, subprocess.SubprocessError, KeyError, ValueError) as error:
        reason = str(error) if isinstance(error, AssertionError) else type(error).__name__
        print(json.dumps({"result": "FAIL", "reason": reason}, ensure_ascii=False), file=sys.stderr)
        sys.exit(1)
