"""角色背包 / 金库物品编辑（直接读写服务端 sqlite：dnf_citris60.sqlite 的 character_items 表）。

item_space 语义（按服务端 CharacterStore/Handlers 源码核对）：
    0 = 主背包（装备在包里也在此栏，格位 3..231）
    1 = 装扮栏（时装）
    2 = 金库（个人仓库，格位 < cargo_capacity）
    3 = 已穿戴装备栏（0..22）
    7 = 宠物栏（宠物蛋/宠物装备/宠物用品）

character_items 列：
    character_id, item_space, slot_index, item_key(道具id), item_count, durability,
    enhance_type, enhance_value, created_at, sealed, item_attr, quality_seed,
    enchant_card, avatar_sockets, creature_uid, expires_at

字段规则（来自服务端源码）：
    item_attr   : 低 5 位 (&31) = 强化/增幅等级 0..31；高 3 位 (>>5) = 重封次数 0..7
    enchant_card: 附魔宝珠/卡片 的道具 id（0=无附魔）
    sealed      : 1=封装 / 0=已解封
    enhance_type/enhance_value : 强化/增幅的类型与等级（0=无）
    quality_seed: 品级随机种子（-1 表示不适用）
    durability  : 耐久
    expires_at  : 到期 unix 秒（0=永久）
    creature_uid: 宠物实例 id（宠物栏用）

注意：服务端在线时角色背包有内存缓存，直接改库可能被回写覆盖 → 先停 serve/WebGM 再改，改完重启。
"""
from __future__ import annotations

import os
import shutil
import sqlite3
import time
from typing import Dict, List, Optional

SPACE_NAMES = {0: "背包", 1: "装扮栏", 2: "金库", 3: "穿戴装备", 7: "宠物栏"}

ALLOWED_FIELDS = ("item_count", "durability", "enhance_type", "enhance_value", "sealed",
                  "item_attr", "quality_seed", "enchant_card", "expires_at", "creature_uid")

_INT_RANGE = {
    "item_count": (1, 10_000_000),
    "durability": (0, 100_000),
    "enhance_type": (0, 255),
    "enhance_value": (0, 255),
    "sealed": (0, 1),
    "item_attr": (0, 255),
    "quality_seed": (-2147483648, 2147483647),
    "enchant_card": (0, 2147483647),
    "expires_at": (0, 4102444800),
    "creature_uid": (0, 2147483647),
}

_backup_done = set()


def connect(db_path: str, readonly: bool = True) -> sqlite3.Connection:
    if readonly:
        return sqlite3.connect(f"file:{db_path}?mode=ro", uri=True, timeout=5)
    return sqlite3.connect(db_path, timeout=5)


def _backup_once(db_path: str) -> str:
    """写库前用 sqlite 在线备份做一致性快照（每进程每库只做一次，保留 10 份）。"""
    if db_path in _backup_done:
        return ""
    os.makedirs(os.path.dirname(os.path.abspath(db_path)) + "/backup_shopstudio", exist_ok=True)
    tag = time.strftime("%Y%m%d_%H%M%S")
    dst_dir = os.path.join(os.path.dirname(os.path.abspath(db_path)), "backup_shopstudio")
    dst = os.path.join(dst_dir, os.path.basename(db_path) + f".{tag}")
    src = sqlite3.connect(f"file:{db_path}?mode=ro", uri=True, timeout=5)
    try:
        con = sqlite3.connect(dst)
        with con:
            src.backup(con)
        con.close()
    finally:
        src.close()
    # 只留最近 10 份
    files = sorted(os.listdir(dst_dir))
    for f in files[:-10]:
        try:
            os.remove(os.path.join(dst_dir, f))
        except OSError:
            pass
    _backup_done.add(db_path)
    return dst


def list_chars(db_path: str) -> List[dict]:
    con = connect(db_path)
    try:
        rows = con.execute(
            "SELECT character_id,name,job,level,account_id,gold,cargo_capacity FROM characters ORDER BY character_id"
        ).fetchall()
        return [{"id": r[0], "name": r[1], "job": r[2], "level": r[3], "account": r[4],
                 "gold": r[5], "cargo_capacity": r[6]} for r in rows]
    finally:
        con.close()


def list_items(db_path: str, char_id: int, space: Optional[int] = None) -> List[dict]:
    con = connect(db_path)
    try:
        sql = ("SELECT item_space,slot_index,item_key,item_count,durability,enhance_type,enhance_value,"
               "sealed,item_attr,quality_seed,enchant_card,creature_uid,expires_at,created_at "
               "FROM character_items WHERE character_id=?")
        args: list = [char_id]
        if space is not None:
            sql += " AND item_space=?"
            args.append(space)
        sql += " ORDER BY item_space,slot_index"
        out = []
        for r in con.execute(sql, args):
            out.append({
                "space": r[0], "spaceName": SPACE_NAMES.get(r[0], f"space{r[0]}"), "slot": r[1],
                "itemKey": r[2], "count": r[3], "durability": r[4],
                "enhanceType": r[5], "enhanceValue": r[6], "sealed": r[7],
                "itemAttr": r[8], "upgrade": (r[8] & 31), "reseal": (r[8] >> 5),
                "qualitySeed": r[9], "enchantCard": r[10], "creatureUid": r[11],
                "expiresAt": r[12], "createdAt": r[13],
            })
        return out
    finally:
        con.close()


def _validate(field: str, value: int) -> int:
    if field not in ALLOWED_FIELDS:
        raise KeyError(f"不允许修改的字段: {field}")
    lo, hi = _INT_RANGE[field]
    v = int(value)
    if not (lo <= v <= hi):
        raise ValueError(f"{field}={v} 超出范围 [{lo}, {hi}]")
    return v


def update_item(db_path: str, char_id: int, space: int, slot: int, fields: Dict[str, int]) -> dict:
    sets, args = [], []
    for k, v in fields.items():
        v = _validate(k, v)
        sets.append(f"{k}=?")
        args.append(v)
    if not sets:
        raise ValueError("没有要修改的字段")
    _backup_once(db_path)
    con = connect(db_path, readonly=False)
    try:
        cur = con.execute(f"UPDATE character_items SET {','.join(sets)} WHERE character_id=? AND item_space=? AND slot_index=?",
                          args + [char_id, space, slot])
        con.commit()
        if cur.rowcount == 0:
            raise KeyError("找不到该物品行")
        return {"updated": cur.rowcount}
    finally:
        con.close()


def delete_item(db_path: str, char_id: int, space: int, slot: int) -> dict:
    _backup_once(db_path)
    con = connect(db_path, readonly=False)
    try:
        cur = con.execute("DELETE FROM character_items WHERE character_id=? AND item_space=? AND slot_index=?",
                          (char_id, space, slot))
        con.commit()
        if cur.rowcount == 0:
            raise KeyError("找不到该物品行")
        return {"deleted": cur.rowcount}
    finally:
        con.close()


def add_item(db_path: str, char_id: int, space: int, slot: int, item_key: int, count: int = 1) -> dict:
    if space not in SPACE_NAMES:
        raise ValueError(f"未知空间 {space}")
    if slot < 0 or slot > 300:
        raise ValueError(f"格位 {slot} 不合法")
    count = _validate("item_count", count)
    _backup_once(db_path)
    con = connect(db_path, readonly=False)
    try:
        exists = con.execute("SELECT 1 FROM character_items WHERE character_id=? AND item_space=? AND slot_index=?",
                             (char_id, space, slot)).fetchone()
        if exists:
            raise RuntimeError(f"角色{char_id} {SPACE_NAMES[space]} 第{slot}格已有物品")
        con.execute(
            "INSERT INTO character_items(character_id,item_space,slot_index,item_key,item_count,durability,"
            "enhance_type,enhance_value,sealed,item_attr,quality_seed,enchant_card,avatar_sockets,creature_uid,expires_at) "
            "VALUES(?,?,?,?,?,0,0,0,0,0,-1,0,zeroblob(30),0,0)",
            (char_id, space, slot, int(item_key), count))
        con.commit()
        return {"added": 1}
    finally:
        con.close()
