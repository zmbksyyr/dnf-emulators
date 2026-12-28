"""中文道具名 -> 英文名建议（name2）。

策略（按可信度从高到低）：
 1. 语料精确匹配：扫描 PVF 的 `stackable/stackable.chn.str` / `equipment/equipment.chn.str`，
    收集 `name_X`(中) 与 `name2_X`(英) 成对条目；新名字若与已有道具同名直接返回官方英文名。
 2. 词典 + 规则：内置 DNF 常用词表（长词优先匹配）；"A的B" 译为 "A's B"；未知汉字用 pypinyin 音译（没装 pypinyin 则该段保留原字）。
 3. 兜底：译不出任何东西就原样返回。
本模块只做"建议"，最终以用户在界面里确认/修改的 name2 为准。
"""
from __future__ import annotations

import re
from typing import Dict, Optional

# 人工整理的 DNF 常用词表（长词优先）
_DICT: Dict[str, str] = {
    "袖珍罐": "Pot", "袖珍": "Mini", "宝箱": "Treasure Box", "礼盒": "Gift Box", "礼物盒": "Gift Box",
    "盒子": "Box", "箱子": "Box", "礼包": "Package", "包裹": "Package", "福袋": "Lucky Bag",
    "硬币": "Coin", "金币": "Gold", "银币": "Silver Coin", "铜币": "Copper Coin", "代币券": "Token",
    "购物券": "Coupon", "优惠券": "Coupon", "兑换券": "Exchange Ticket", "入场券": "Entry Ticket",
    "邀请函": "Invitation", "挑战券": "Challenge Ticket", "优惠": "Discount", "活动": "Event",
    "券": "Ticket", "票": "Ticket", "徽章": "Emblem", "勋章": "Medal", "纹章": "Crest",
    "碎片": "Fragment", "结晶": "Crystal", "结晶体": "Crystal", "材料": "Material", "素材": "Material",
    "宝石": "Gem", "钻石": "Diamond", "灵魂": "Soul", "气息": "Energy", "能量": "Energy",
    "药水": "Potion", "药剂": "Potion", "恢复剂": "Recovery Potion", "恢复": "Recovery",
    "复活币": "Revive Token", "抗疲劳": "Fatigue Recovery", "疲劳": "Fatigue", "魔力": "Mana",
    "生命": "Life", "祝福": "Blessing", "庇佑": "Blessing", "庇护": "Blessing", "守护": "Guardian",
    "保护": "Protection", "契约": "Contract", "契约书": "Contract", "史诗": "Epic", "稀有": "Rare",
    "神器": "Unique", "传说": "Legendary", "传承": "Legacy", "活动礼盒": "Event Gift Box",
    "挑战": "Challenge", "无限": "Unlimited", "宇宙之眼": "Cosmo Eye", "宇宙": "Cosmo", "之眼": "Eye",
    "源助力": "Source Pot", "助力": "Boost", "强化": "Enhance", "增幅": "Amplify", "锻造": "Refine",
    "调整箱": "Adjust Box", "品级": "Grade", "魔锤": "Magic Hammer", "锤": "Hammer", "雷米": "Remy",
    "雷米的援助": "Remy's Aid", "援助": "Aid", "时装": "Avatar", "装扮": "Avatar", "服装": "Costume",
    "称号": "Title", "宠物蛋": "Creature Egg", "宠物": "Creature", "装备": "Equipment", "武器": "Weapon",
    "防具": "Armor", "首饰": "Accessory", "戒指": "Ring", "项链": "Necklace", "手镯": "Bracelet",
    "宝珠": "Orb", "卡片": "Card", "图章": "Stamp", "印章": "Seal", "钥匙": "Key", "宝箱钥匙": "Chest Key",
    "卷轴": "Scroll", "设计图": "Recipe", "制作图": "Recipe", "图纸": "Blueprint", "配方": "Recipe",
    "技能书": "Skill Book", "技能": "Skill", "经验": "EXP", "经验值": "EXP", "成长": "Growth",
    "幸运": "Lucky", "幸运光环": "Lucky Aura", "光环": "Aura", "称号光环": "Title Aura",
    "称号簿": "Title Book", "任务": "Quest", "每日": "Daily", "周常": "Weekly", "月卡": "Monthly Card",
    "新手": "Novice", "冒险": "Adventure", "冒险家": "Adventurer", "勇士": "Warrior", "英雄": "Hero",
    "传说装备": "Legendary Equipment", "史诗装备": "Epic Equipment", "深渊": "Abyss", "地下城": "Dungeon",
    "副本": "Dungeon", "领主": "Boss", "怪物": "Monster", "世界": "World", "大陆": "Continent",
    "天空": "Sky", "海洋": "Ocean", "火焰": "Flame", "烈焰": "Blaze", "燃魂": "Blazing Soul",
    "冰霜": "Frost", "雷电": "Thunder", "光明": "Light", "黑暗": "Dark", "暗影": "Shadow",
    "黄金": "Gold", "白金": "Platinum", "钻石级": "Diamond", "典藏": "Collection", "珍藏": "Collection",
    "纪念": "Memorial", "周年": "Anniversary", "庆典": "Celebration", "生日": "Birthday", "节日": "Festival",
    "新春": "New Year", "国庆": "National Day", "中秋": "Mid-Autumn", "圣诞": "Christmas",
    "限定": "Limited", "特别": "Special", "特殊": "Special", "普通": "Normal", "高级": "Advanced",
    "低级": "Low-level", "中级": "Mid-level", "上级": "High-level", "极品": "Supreme", "完美": "Perfect",
    "神秘": "Mystery", "秘密": "Secret", "魔法": "Magic", "魔力结晶": "Mana Crystal", "星": "Star",
    "星星": "Star", "月亮": "Moon", "太阳": "Sun", "心": "Heart", "桃心": "Heart", "玫瑰": "Rose",
    "红玫瑰": "Red Rose", "蓝玫瑰": "Blue Rose", "花": "Flower", "花朵": "Flower", "种子": "Seed",
    "树苗": "Sapling", "果实": "Fruit", "水果": "Fruit", "面包": "Bread", "肉": "Meat", "鱼": "Fish",
    "酒": "Wine", "饮料": "Drink", "食物": "Food", "料理": "Cuisine", "药": "Medicine",
    "锻造券": "Refine Ticket", "强化券": "Enhance Ticket", "增幅券": "Amplify Ticket",
    "保护券": "Protection Ticket", "纯净的": "Pure ", "增幅书": "Amplify Book", "黄金书": "Gold Book",
    "服务器喇叭": "Server Megaphone", "喇叭": "Megaphone", "喇叭券": "Megaphone Ticket",
    "复活": "Revive", "回城": "Return", "传送": "Teleport", "移动": "Move", "速度": "Speed",
    "粉色": "Pink", "红色": "Red", "蓝色": "Blue", "黄色": "Yellow", "绿色": "Green", "紫色": "Purple",
    "白色": "White", "黑色": "Black", "金色": "Golden", "银色": "Silver", "桃": "Peach",
    "春节": "Spring Festival", "新春": "New Year", "派对": "Party", "抽奖券": "Lottery Ticket",
    "卡片": "Card", "高级": "High-grade", "武器": "Weapon", "罐子": "Pot", "神秘罐子": "Mystery Pot",
    "呱宝": "Guabao", "宝物": "Treasure", "勇士": "Warrior", "礼": "Gift",
}

_CJK = re.compile(r"[\u4e00-\u9fff]")


def _pinyin(seg: str) -> str:
    try:
        from pypinyin import lazy_pinyin  # type: ignore
    except Exception:
        return seg
    out = []
    for syl in lazy_pinyin(seg):
        if syl:
            out.append(syl)
    if not out:
        return seg
    p = "".join(out)
    return p[:1].upper() + p[1:]


def _tidy(s: str) -> str:
    s = re.sub(r"\s+", " ", s).strip()
    s = re.sub(r"\s*'\s*s\b", "'s", s)
    s = re.sub(r"\s+([,.;:!?%)])", r"\1", s)
    s = re.sub(r"([(])\s+", r"\1", s)

    def cap(m):
        w = m.group(0)
        return w[:1].upper() + w[1:] if w.islower() else w
    # 撇号后面的 s 不大写（A's 而不是 A'S）
    return re.sub(r"(?<!['\u2019])[A-Za-z]+", cap, s)


def translate_core(s: str) -> str:
    parts = []
    buf = ""
    i = 0
    n = len(s)
    while i < n:
        ch = s[i]
        if _CJK.match(ch):
            hit = None
            for L in range(min(8, n - i), 0, -1):
                sub = s[i:i + L]
                if sub in _DICT and all(_CJK.match(c) for c in sub):
                    hit = (sub, _DICT[sub])
                    break
            if hit:
                if buf:
                    parts.append(_pinyin(buf)); buf = ""
                parts.append(hit[1]); i += len(hit[0])
            else:
                buf += ch; i += 1
        else:
            if buf:
                parts.append(_pinyin(buf)); buf = ""
            parts.append(ch); i += 1
    if buf:
        parts.append(_pinyin(buf))
    return _tidy(" ".join(x for x in parts if x and x.strip()))


def english_name(zh: str, corpus: Optional[Dict[str, str]] = None) -> dict:
    """返回 {en, source}；source ∈ corpus / rule / same。"""
    zh = (zh or "").strip()
    if not zh:
        return {"en": "", "source": "empty"}
    if corpus and zh in corpus and corpus[zh]:
        return {"en": corpus[zh], "source": "corpus"}
    # "A的B" -> "A's B"
    if zh.count("的") == 1:
        a, b = zh.split("的")
        ea, eb = translate_core(a), translate_core(b)
        if ea and eb and (_CJK.search(a) or _CJK.search(b)):
            en = _tidy(f"{ea}'s {eb}")
            if _CJK.search(en) is None:
                return {"en": en, "source": "rule"}
    en = translate_core(zh)
    if en and _CJK.search(en) is None and en != zh:
        return {"en": en, "source": "rule"}
    return {"en": zh, "source": "same"}
