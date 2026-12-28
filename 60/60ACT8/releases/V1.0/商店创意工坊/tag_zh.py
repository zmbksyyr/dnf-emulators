"""PVF 脚本字段名 -> 中文释义（给"脚本数值字段"面板显示用）。大小写不敏感；查不到原样显示。"""
from __future__ import annotations

_D = {
    # 通用 / 道具 / 装备
    "grade": "品级", "creation rate": "生成率", "rarity": "稀有度", "weight": "重量",
    "minimum level": "最低等级", "price": "商店售价", "value": "出售价(回收价)", "cool time": "冷却时间",
    "durability": "耐久度", "sub type": "子类型", "equipment type": "装备类型",
    "attach type": "绑定类型", "trade": "可交易", "stack limit": "堆叠上限", "usable job": "可用职业",
    "stackable type": "道具类型", "need material": "兑换材料", "move wav": "移动音效",
    "expiration date": "到期时间", "usable period": "可用时段", "item group name": "物品分组",
    "name": "名称", "name2": "英文名", "explain": "描述", "basic explain": "基础说明",
    "flavor text": "说明文本", "icon": "图标", "field image": "地面掉落图", "int data": "奖池数据",
    "citris legacy count": "三列奖池标记", "set item master": "所属套装", "minimum level": "最低等级",
    # 属性
    "physical attack": "物理攻击力", "magical attack": "魔法攻击力",
    "equipment physical attack": "装备物理攻击力", "equipment magical attack": "装备魔法攻击力",
    "equipment physical defense": "装备物理防御力", "equipment magical defense": "装备魔法防御力",
    "physical defense": "物理防御力", "magical defense": "魔法防御力",
    "hp max": "HP 上限(生命值上限)", "mp max": "MP 上限(魔法值上限)",
    "hp regen speed": "HP 回复速度", "mp regen speed": "MP 回复速度",
    "attack speed": "攻击速度", "move speed": "移动速度", "cast speed": "施放速度",
    "hit recovery": "硬直恢复", "jump power": "跳跃力", "hit rate": "命中率", "evasion rate": "回避率",
    "fire resistance": "火属性抗性", "water resistance": "冰属性抗性",
    "dark resistance": "暗属性抗性", "light resistance": "光属性抗性",
    "all elemental resistance": "全属性抗性", "all activestatus resistance": "全异常状态抗性",
    "attack element": "攻击属性", "weapon speed": "武器速度", "room list move speed rate": "城镇移动速度倍率",
    "stuck resistance": "硬直抗性", "all stat": "全属性(四维)", "strength": "力量",
    "vitality": "体力", "intelligence": "智力", "spirit": "精神",
}
_LOWER = {k.lower(): v for k, v in _D.items()}


def zh(tag: str) -> str:
    return _LOWER.get((tag or "").strip().lower(), "")
