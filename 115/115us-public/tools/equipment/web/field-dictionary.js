/*
 * 115US 装备模拟器 · 内置字段字典（离线可用）
 * 标记口径：affectsTooltip / clientRead / serverRead = 'yes' | 'no' | 'unknown'
 * unknown 一律在界面显示「未知」，不要当成「是」。
 * 来源：115US Script.pvf 实测样例 + 开发资料/PVF知识库 + P4 词缀取证；未取证的语义在 explain 中注明。
 */
(function () {
  var S_EQU = 'equipment/character/common/jacket/cloth/100051242.equ';
  var S_SHOULDER = 'equipment/character/common/shoulder/plate/100190003.equ';
  var S_WEAPON = 'equipment/character/swordman/weapon/ssword/101000001.equ';
  var S_CBOW = 'equipment/character/archer/weapon/cbow/117020126.equ';
  var S_44012 = 'etc/newrandomoption/newrandomoption/random/armor/newrandomoption_r_44012.etc';
  var S_44001 = 'etc/newrandomoption/newrandomoption/random/armor/newrandomoption_r_44001.etc';
  var S_40001 = 'etc/newrandomoption/newrandomoption/random/common/newrandomoption_r_40001.etc';
  var S_59996 = 'etc/newrandomoption/newrandomoption/common/dummy/newrandomoption_r_59996.etc';
  var S_P3 = 'etc/newrandomoption/newrandomoption/jacket/newrandomoption_p_3.etc';

  function F(section, key, cn, where, type, range, example, tt, cr, sr, category, explain, samples) {
    return {
      section: section, key: key, cn: cn, where: where, type: type, range: range,
      example: example, affectsTooltip: tt, clientRead: cr, serverRead: sr,
      category: category, explain: explain, samples: samples || []
    };
  }

  var A = [];

  /* ========== 固定属性（.equ 顶层节） ========== */
  A.push(F('通用', 'name', '装备名称', '[name]', '字符串引用 / 反引号串', '字符串表 <3::...> 或字面文本', '`星辰百变上衣`', 'yes', 'yes', 'no', '固定属性',
    '决定物品名称显示。改字符串表内容只改显示；改引用键可能显示空白或键名。', [S_EQU]));
  A.push(F('通用', 'basic explain', '基础说明', '[basic explain]', '字符串引用', '字符串表 <3::...>', '`技能伤害 +4%%`', 'yes', 'yes', 'no', '固定属性',
    '悬浮提示中的基础说明文本。只影响显示，不影响数值。', [S_SHOULDER]));
  A.push(F('通用', 'flavor text', '风味文本', '[flavor text]', '字符串引用', '字符串表 <3::...>', '`可以通过装备之力魔法书…`', 'yes', 'yes', 'no', '固定属性',
    '物品说明的补充文本，只影响显示。', [S_EQU]));
  A.push(F('通用', 'grade', '品级', '[grade]', '整数', '实测 67~111；101 以上常见于 105 级定制史诗', '111', 'yes', 'yes', 'unknown', '固定属性',
    '品级档位，影响排序、掉落筛选与分解产出。服务端是否参与判定未取证。', [S_EQU]));
  A.push(F('通用', 'rarity', '稀有度', '[rarity]', '整数', '实测 2/3/4', '4', 'yes', 'yes', 'unknown', '固定属性',
    '稀有度档位（颜色/边框）。具体枚举值与服务端读取未取证。', [S_EQU]));
  A.push(F('通用', 'minimum level', '最低穿戴等级', '[minimum level]', '整数', '0~110（本包实测 65/80/100/105）', '105', 'yes', 'yes', 'unknown', '固定属性',
    '低于该等级无法穿戴。实机已验证客户端限制；服务端是否复核未取证。', [S_EQU]));
  A.push(F('通用', 'usable job', '可用职业', '[usable job]', '闭合块 + 职业 token', '`[all]` 或 `[swordman]` 等', '`[all]`', 'yes', 'yes', 'unknown', '固定属性',
    '块内列出可穿戴职业。列表外职业无法穿戴。服务端是否复核未取证。', [S_EQU]));
  A.push(F('通用', 'attach type', '封装/交易类型', '[attach type]', 'token', '`[trade]` / `[free]` / `[sealing]` 等', '`[trade]`', 'yes', 'yes', 'unknown', '固定属性',
    '交易、封装、绑定规则。改错会变成可交易或无法交易。', [S_EQU]));
  A.push(F('通用', 'part set index', '套装归属索引', '[part set index]', '整数', '套装/部位组键', '16073', 'yes', 'yes', 'unknown', '固定属性',
    '套装归属键。改错会导致套装不触发或串套。16073 为 105 级定制史诗部位组。', [S_EQU]));
  A.push(F('通用', 'equipment type', '装备部位', '[equipment type]', 'token + 整数', '`[coat]` `[pants]` `[shoulder]` `[waist]` `[shoes]` `[amulet]` `[wrist]` `[ring]` `[support]` `[magic stone]` `[earring]` `[weapon]` + 部位编号', '`[coat]` 21', 'yes', 'yes', 'unknown', '固定属性',
    '决定占用哪个装备槽、可吃哪个词条池。token 与数字不匹配可能穿不上。', [S_EQU, S_WEAPON]));
  A.push(F('通用', 'sub type', '子类型', '[sub type]', '整数', '按部位定义', '0 / 2 / 4', 'yes', 'yes', 'unknown', '固定属性',
    '部位子类型（例如武器细分）。具体枚举未在本轮取全。', [S_EQU, S_WEAPON]));
  A.push(F('通用', 'physical attack', '力量（四维）', '[physical attack]', '整数', '可负', '77（117020002）', 'yes', 'yes', 'unknown', '固定属性',
    '四维之一：力量。注意不是物理攻击力——真正的物攻是 [equipment physical attack]。105 级自定义史诗单件四维通常只有 22~37。词条池不产出四维；四维来自装备模板（root + 分节）、增幅（181B 实例记录）、附魔、角色成长。', [S_EQU, S_CBOW]));
  A.push(F('通用', 'add physical attack', '追加力量（四维）', '[add physical attack]', '整数', '可负', '91', 'yes', 'yes', 'unknown', '固定属性',
    '四维族：力量的追加值。与 [equipment physical attack]（物攻）不是一回事。', [S_EQU]));
  A.push(F('通用', 'magical attack', '智力（四维）', '[magical attack]', '整数', '可负', '37 / 46', 'yes', 'yes', 'unknown', '固定属性',
    '四维之一：智力。真正的魔攻是 [equipment magical attack]。玩家面板智力同样主要来自增幅/附魔/角色成长等下层。', [S_EQU, S_WEAPON]));
  A.push(F('通用', 'add magical attack', '追加智力（四维）', '[add magical attack]', '整数', '可负', '91', 'yes', 'yes', 'unknown', '固定属性',
    '四维族：智力的追加值。', [S_EQU]));
  A.push(F('通用', 'separate attack', '独立攻击力', '[separate attack]', '两个整数', '基础值 + 强化值', '388 263', 'yes', 'yes', 'unknown', '固定属性',
    '独立攻击力（固伤职业核心）。本包实测为两个数，常见为「基础 强化」。', [S_WEAPON, S_CBOW]));
  A.push(F('通用', 'add separate attack', '追加独立攻击力', '[add separate attack]', '两个整数', '可负', '1 1', 'yes', 'yes', 'unknown', '固定属性',
    '独立攻击追加值。', [S_WEAPON]));
  A.push(F('通用', 'physical defense', '体力（四维）', '[physical defense]', '整数', '可负', '37', 'yes', 'yes', 'unknown', '固定属性',
    '四维之一：体力。真正的物防是 [equipment physical defense]。', [S_EQU]));
  A.push(F('通用', 'magical defense', '精神（四维）', '[magical defense]', '整数', '可负', '37', 'yes', 'yes', 'unknown', '固定属性',
    '四维之一：精神。真正的魔防是 [equipment magical defense]。', [S_EQU]));
  A.push(F('通用', 'equipment physical attack', '物理攻击力（装备物攻）', '[equipment physical attack]', '两个整数', '基础值 + 强化值', '621 574', 'yes', 'yes', 'unknown', '固定属性',
    '真正的物理攻击力（不是力量）。武器/装备本体，常见两个数（基础/强化）。', [S_WEAPON, S_CBOW]));
  A.push(F('通用', 'equipment magical attack', '魔法攻击力（装备魔攻）', '[equipment magical attack]', '两个整数', '基础值 + 强化值', '752 695', 'yes', 'yes', 'unknown', '固定属性',
    '真正的魔法攻击力（不是智力）。装备本体魔攻。', [S_WEAPON, S_CBOW]));
  A.push(F('通用', 'equipment physical defense', '物理防御力（装备物防）', '[equipment physical defense]', '两个整数', '基础值 + 强化值', '1452 1344', 'yes', 'yes', 'unknown', '固定属性',
    '真正的物理防御力（不是体力）。防具本体物防。', [S_EQU]));
  A.push(F('通用', 'equipment magical defense', '魔法防御力（装备魔防）', '[equipment magical defense]', '两个整数', '基础值 + 强化值', '37 37', 'yes', 'yes', 'unknown', '固定属性',
    '真正的魔法防御力（不是精神）。防具本体魔防。本包部分模板未出现该节。', [S_EQU]));
  A.push(F('通用', 'add equipment physical defense', '追加装备物理防御', '[add equipment physical defense]', '两个整数', '可负', '40 40', 'yes', 'yes', 'unknown', '固定属性',
    '装备物理防御的追加值。', [S_SHOULDER]));
  A.push(F('通用', 'add equipment magical defense', '追加装备魔法防御', '[add equipment magical defense]', '两个整数', '可负', '—', 'yes', 'yes', 'unknown', '固定属性',
    '装备魔法防御的追加值。本包样例未命中该节。', []));
  A.push(F('通用', 'attack speed', '攻击速度', '[attack speed]', '整数', '可负；本包实测 -80、+80', '-80 / 80', 'yes', 'yes', 'unknown', '固定属性',
    '固定攻速值。负值会降攻速。与 [add attack speed] 分开。', [S_CBOW]));
  A.push(F('通用', 'add attack speed', '追加攻击速度', '[add attack speed]', '整数', '可负', '—', 'yes', 'yes', 'unknown', '固定属性',
    '攻速追加值。本包样例未命中该节。', []));
  A.push(F('通用', 'cast speed', '施放速度', '[cast speed]', '整数', '可负', '20', 'yes', 'yes', 'unknown', '固定属性',
    '固定施放速度。', [S_WEAPON]));
  A.push(F('通用', 'add cast speed', '追加施放速度', '[add cast speed]', '整数', '可负', '30', 'yes', 'yes', 'unknown', '固定属性',
    '施放速度追加值。', [S_WEAPON]));
  A.push(F('通用', 'move speed', '移动速度', '[move speed]', '整数', '可负', '—', 'yes', 'yes', 'unknown', '固定属性',
    '固定移动速度。本包样例未命中该节；词条侧见 newrandomoption 的 [move speed]。', []));
  A.push(F('通用', 'add move speed', '追加移动速度', '[add move speed]', '整数', '可负', '—', 'yes', 'yes', 'unknown', '固定属性',
    '移动速度追加值。本包样例未命中该节。', []));
  A.push(F('通用', 'physical critical hit', '物理暴击率', '[physical critical hit]', '整数', '按客户端缩放显示', '—', 'yes', 'yes', 'unknown', '固定属性',
    '物理暴击率。PVF 整数与面板百分比的换算未在本轮取证。', []));
  A.push(F('通用', 'magical critical hit', '魔法暴击率', '[magical critical hit]', '整数', '按客户端缩放显示', '2', 'yes', 'yes', 'unknown', '固定属性',
    '魔法暴击率。PVF 整数与面板百分比的换算未在本轮取证。', [S_WEAPON]));
  A.push(F('通用', 'HP MAX', 'HP 最大值', '[HP MAX]', '整数', '绝对值', '—', 'yes', 'yes', 'unknown', '固定属性',
    'HP 上限固定值。本包 .equ 样例未命中；词条侧 40001 为 [HP MAX] 600。', [S_40001]));
  A.push(F('通用', 'MP MAX', 'MP 最大值', '[MP MAX]', '整数', '绝对值', '—', 'yes', 'yes', 'unknown', '固定属性',
    'MP 上限固定值。本包样例未命中。', []));
  A.push(F('通用', 'HP recovery', 'HP 回复', '[HP recovery]', '整数', '绝对值/按秒', '—', 'yes', 'yes', 'unknown', '固定属性',
    'HP 回复。具体单位与生效频率未取证。', []));
  A.push(F('通用', 'MP recovery', 'MP 回复', '[MP recovery]', '整数', '绝对值/按秒', '—', 'yes', 'yes', 'unknown', '固定属性',
    'MP 回复。具体单位与生效频率未取证。', []));
  A.push(F('通用', 'all elemental resistance', '全属性抗性', '[all elemental resistance]', '整数', '可负', '3', 'yes', 'yes', 'unknown', '固定属性',
    '全属性抗性。词条 P_ 系列可见；本包 .equ 顶层样例未命中。', [S_P3]));
  A.push(F('通用', 'fire resistance', '火属性抗性', '[fire resistance]', '整数', '可负', '—', 'yes', 'yes', 'unknown', '固定属性',
    '火抗。词条侧常见 -100 作为代价换收益。', []));
  A.push(F('通用', 'water resistance', '冰属性抗性', '[water resistance]', '整数', '可负', '—', 'yes', 'yes', 'unknown', '固定属性',
    '冰抗（游戏内 water 常指冰）。', []));
  A.push(F('通用', 'light resistance', '光属性抗性', '[light resistance]', '整数', '可负', '—', 'yes', 'yes', 'unknown', '固定属性',
    '光抗。', []));
  A.push(F('通用', 'shadow resistance', '暗属性抗性', '[shadow resistance]', '整数', '可负', '—', 'yes', 'yes', 'unknown', '固定属性',
    '暗抗。', []));
  A.push(F('通用', 'fire attack', '火属性强化', '[fire attack]', '整数', '可负', '—', 'yes', 'yes', 'unknown', '固定属性',
    '火属性强化值。词条侧常写作 elemental attack。本包 .equ 样例未命中该键。', []));
  A.push(F('通用', 'water attack', '冰属性强化', '[water attack]', '整数', '可负', '—', 'yes', 'yes', 'unknown', '固定属性',
    '冰属性强化值。本包 .equ 样例未命中该键。', []));
  A.push(F('通用', 'light attack', '光属性强化', '[light attack]', '整数', '可负', '—', 'yes', 'yes', 'unknown', '固定属性',
    '光属性强化值。本包 .equ 样例未命中该键。', []));
  A.push(F('通用', 'shadow attack', '暗属性强化', '[shadow attack]', '整数', '可负', '—', 'yes', 'yes', 'unknown', '固定属性',
    '暗属性强化值。本包 .equ 样例未命中该键。', []));
  A.push(F('通用', 'all elemental attack', '全属性强化', '[all elemental attack]', '整数', '可负', '30', 'yes', 'yes', 'unknown', '固定属性',
    '全属性强化。117020126 的基础说明写「所有属性强化 +30」，实际在 [stat by condition] 的 all elemental attack 30。', [S_CBOW]));
  A.push(F('通用', 'inventory limit', '负重上限', '[inventory limit]', '整数', '绝对值', '5000', 'yes', 'yes', 'unknown', '固定属性',
    '增加负重上限。常见于 40024 复合词条。', [S_40001]));
  A.push(F('通用', 'durability', '耐久度', '[durability]', '整数', '装备耐久上限', '48 / 60', 'yes', 'yes', 'unknown', '固定属性',
    '耐久上限。改 0 或极大值会影响修理逻辑。', [S_EQU, S_WEAPON]));
  A.push(F('通用', 'weight', '重量', '[weight]', '整数', '单位重量', '800 / 1400 / 3100', 'yes', 'yes', 'unknown', '固定属性',
    '物品重量，影响负重。', [S_EQU, S_WEAPON]));
  A.push(F('通用', 'price', 'NPC 售价', '[price]', '整数', '金币', '155400', 'yes', 'yes', 'unknown', '固定属性',
    '玩家从 NPC 买入的价格。不改强度。', [S_EQU]));
  A.push(F('通用', 'repair price', '修理费', '[repair price]', '整数', '金币', '124320', 'yes', 'yes', 'unknown', '固定属性',
    '修理基础费用。', [S_EQU]));
  A.push(F('通用', 'add repair price', '追加修理费', '[add repair price]', '整数', '可负', '3845', 'yes', 'yes', 'unknown', '固定属性',
    '修理费附加。', [S_SHOULDER]));
  A.push(F('通用', 'value', '玩家卖出价', '[value]', '整数', '金币', '124320', 'yes', 'yes', 'unknown', '固定属性',
    '玩家卖给商店得到的价格。', [S_EQU]));
  A.push(F('通用', 'add value', '卖价修正', '[add value]', '整数', '可负', '-123200', 'yes', 'yes', 'unknown', '固定属性',
    '卖价附加修正。', [S_EQU]));
  A.push(F('通用', 'creation rate', '生成/掉落权重', '[creation rate]', '整数', '0 或权重', '0', 'no', 'yes', 'unknown', '固定属性',
    '参与随机生成/掉落的权重，0 通常等于不参与。不影响 tooltip。', [S_SHOULDER]));
  A.push(F('通用', 'cool time', '使用冷却', '[cool time]', '整数', '毫秒', '10000', 'no', 'yes', 'unknown', '固定属性',
    '物品使用冷却（如装备主动效果），不是技能 CD。', [S_EQU]));
  A.push(F('通用', 'item group name', '物品组名', '[item group name]', '反引号串', '内部组名', '`cl coat`', 'no', 'yes', 'unknown', '固定属性',
    '物品分组标识，供排序/筛选/掉落组使用。', [S_EQU]));
  A.push(F('通用', 'move wav', '拾取/移动音效', '[move wav]', '反引号串', '音效名', '`CLOTH_TOUCH`', 'no', 'yes', 'no', '固定属性',
    '物品移动/拾取音效，只影响客户端表现。', [S_EQU]));
  A.push(F('通用', 'icon', '图标', '[icon]', '反引号串 + 整数', 'NPK 内路径 + 图标索引', '`item/new_equipment/...img` 112', 'yes', 'yes', 'no', '固定属性',
    '物品图标。路径错或索引错会显示空白/错误图标。', [S_EQU]));
  A.push(F('通用', 'field image', '掉落地面图标', '[field image]', '反引号串 + 整数', 'NPK 路径 + 索引', '`Item/field_equip.img` 0', 'yes', 'yes', 'no', '固定属性',
    '掉落在地面的显示图标。', [S_EQU]));
  A.push(F('通用', 'icon marks', '图标角标', '[icon marks]', '闭合块：反引号串 + 整数', 'NPK 路径 + 索引，可多条', '`Item/IconMark.img` 647', 'yes', 'yes', 'no', '固定属性',
    '图标上的角标（活动/稀有度等）。', [S_EQU]));
  A.push(F('通用', 'animation job', '动画职业', '[animation job]', '反引号 token', '职业 token', '`[swordman]`', 'yes', 'yes', 'no', '固定属性',
    '武器外观动画所属职业。', [S_WEAPON]));
  A.push(F('通用', 'variation', '外观变体', '[variation]', '两个整数', '变体号 + 参数', '11 0 / 24 0', 'yes', 'yes', 'no', '固定属性',
    '装备外观变体。', [S_WEAPON, S_CBOW]));
  A.push(F('通用', 'layer variation', '分层外观', '[layer variation]', '整数 + 反引号串', '图层号 + 资源名', '2790 `sswdc`', 'yes', 'yes', 'no', '固定属性',
    '武器/装备的图层外观资源。', [S_WEAPON]));
  A.push(F('通用', 'skill levelup', '技能等级加成', '[skill levelup]', '闭合块：职业 token + 技能等级 + 数值', '可多组', '`[swordman]` 25 2', 'yes', 'yes', 'unknown', '固定属性',
    '按职业技能等级加技能等级。块内每行通常为「职业 token / 技能等级 / 加成值」。', [S_WEAPON]));
  A.push(F('通用', 'skill data up', '技能数据提升', '[skill data up]', '闭合块', '技能范围/倍率等', '`[level range]` 15 15 `[all]`', 'yes', 'yes', 'unknown', '固定属性',
    '技能数据提升块。词条 R_44001 用它给技能范围 +15%。', [S_44001]));
  A.push(F('通用', 'unique stat by condition', '条件唯一属性', '[unique stat by condition]', '整数 + 属性名 + 单位 + 数值', '条件型面板属性', '0 `skill attack bonus rate` `%` 4', 'yes', 'yes', 'unknown', '固定属性',
    '装备自带的条件属性（常见于 if/then 内）。第一个 0 的含义未取证，属性名后跟单位与数值。', [S_SHOULDER, S_WEAPON]));
  A.push(F('通用', 'equipment damage', '攻击强化', '[equipment damage]', '整数', '面板攻击强化值', '733 / 1168', 'yes', 'yes', 'unknown', '固定属性',
    '装备攻击强化（旧称装备伤害）。与词条 R_44012 的 [equipment damage] 同名字段不同层级。', [S_SHOULDER, S_WEAPON]));
  A.push(F('通用', 'fame value', '声望值', '[fame value]', '整数', '声望', '—', 'yes', 'yes', 'unknown', '固定属性',
    '装备声望。', []));
  A.push(F('通用', 'unique option fame value', '特有词条声望', '[unique option fame value]', '整数', '声望', '748', 'yes', 'yes', 'unknown', '固定属性',
    '定制史诗特有词条提供的声望。', [S_EQU]));
  A.push(F('通用', 'upgrade cost discount', '升级费用折扣', '[upgrade cost discount]', '整数', '百分比/折扣', '—', 'no', 'yes', 'unknown', '固定属性',
    '升级费用折扣。本包样例未命中。', []));
  A.push(F('通用', 'Rental Service', '租赁服务', '[Rental Service]', '整数/开关', '租赁相关', '—', 'no', 'yes', 'unknown', '固定属性',
    '租赁装备相关字段。本包样例未命中。', []));
  A.push(F('通用', 'impossible contents', '禁止内容', '[impossible contents]', '闭合块 + token', '`disjoint` / `gift` 等', '`disjoint` `gift`', 'no', 'yes', 'unknown', '固定属性',
    '禁止对该物品执行的内容（分解/赠礼等）。', [S_WEAPON]));
  A.push(F('通用', 'Force Result Item Rule', '结果物品规则', '[Force Result Item Rule]', '两个整数', '开关/规则', '1 0', 'no', 'yes', 'unknown', '固定属性',
    '结果物品规则开关。资料库未给确定语义，标未知。', [S_SHOULDER]));
  A.push(F('通用', 'disable icon edge image', '禁用图标边框', '[disable icon edge image]', '空节/开关', '出现即生效', '—', 'yes', 'yes', 'unknown', '固定属性',
    '关闭图标边框显示。', [S_EQU]));
  A.push(F('通用', 'parameter category', '参数分类', '[parameter category]', '整数/token', '参数分类', '—', 'yes', 'yes', 'unknown', '固定属性',
    '参数分类标记。本包样例仅 1 处，语义未取证。', []));
  A.push(F('通用', 'item aura', '物品光效', '[item aura]', '闭合块', '光效配置', '—', 'yes', 'yes', 'no', '固定属性',
    '物品光效，只影响显示。', []));
  A.push(F('通用', 'custom ability type', '自定义能力类型', '[custom ability type]', 'token', '`amalgamation enchant` / `artifact option` / `bakal weapon` 等 10 种', '`amalgamation enchant`', 'yes', 'yes', 'unknown', '固定属性',
    '神话/融合/史诗制作等能力类型。与四槽 [create random option] 互斥：全库共现为 0。', [S_CBOW]));
  A.push(F('通用', 'custom ability count', '自定义能力数量', '[custom ability count]', '整数', '1~N', '2', 'yes', 'yes', 'unknown', '固定属性',
    '配合 [custom ability type] 的能力数量。', [S_CBOW]));
  A.push(F('通用', 'random option', '魔法封印开关', '[random option]', '0/1', '0 或 1', '1', 'yes', 'yes', 'unknown', '固定属性',
    '魔法封印（3 槽、1 字节 id、记录 +60..75）的开关，不是四槽自定义属性。与 [create random option] 原生互斥。', []));
  A.push(F('通用', 'remodel local stat table', '改造本地属性表', '[remodel local stat table]', '闭合块：属性名 + 数值', '`equipment physical attack` 190 / `all stats` 20 等', '`all stats` 20', 'yes', 'yes', 'unknown', '固定属性',
    '装备改造的本地属性表。四维在本包以 `all stats` 形式出现，不是可 roll 词条。', [S_CBOW]));
  /* 四维的真实键是 physical attack / magical attack / physical defense / magical defense（见上）。
     词条池不产出四维；四维来自装备模板（root + 分节）、增幅、附魔、角色成长。
     例外：P_3040 / P_3084 / P_3128 / P_3172 / P_3216 / P_3260 六条耳环换装词条
     （均为「技能伤害 +15%」）在 [buff option] 里各带四维 125。 */
  A.push(F('通用', 'stat change', '状态变化条件', '[stat change]', '属性 + 比较符 + 单位 + 数值', '如 `hp` `>` `%` 0', '`hp` `>` `%` 0', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    'if 条件：某属性达到/超过阈值时触发。117020126 用「HP > 0%」触发光谱效果。', [S_CBOW]));
  A.push(F('通用', 'remodel count', '改造次数条件', '[remodel count]', '整数', '改造次数', '5', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    'if 条件：装备改造次数达到 N 时触发。', [S_CBOW]));
  A.push(F('通用', 'cooltime', '条件冷却', '[cooltime]', '整数', '毫秒', '500', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    'if 条件内的冷却时间，不是装备 [cool time]。', [S_CBOW]));

  /* ========== 自定义史诗词条（newrandomoption） ========== */
  A.push(F('词条', 'parameter', '词条参数块', '[parameter]', '闭合块', '包住该词条的全部效果', '—', 'yes', 'yes', 'no', '词条槽位机制',
    '词条效果的主体容器。固定值平铺在这里；随等级变化的数值另在 inline [specific random option level info]。', [S_40001, S_44001]));
  A.push(F('词条', 'combat info', '战斗信息摘要', '[combat info]', '闭合块', '静态摘要值', '[equipment damage] 2860', 'yes', 'yes', 'unknown', '自定义史诗词条',
    '词条的战斗摘要。注意：它不是全量转储，可能只显示一个子集；真正随等级变化的值在 inline 等级表。', [S_44012, S_44001]));
  A.push(F('词条', 'is all random option', '全职业通用词条', '[is all random option]', '0/1', '0 或 1', '1', 'no', 'yes', 'unknown', '自定义史诗词条',
    '标记该词条是否全职业/全部位通用。', [S_44012, S_44001]));
  A.push(F('词条', 'basic explain', '词条基础说明', '[basic explain]', '字符串引用', '字符串表 <33::...>', '`<33::R_44012_basic_explain>`', 'yes', 'yes', 'no', '自定义史诗词条',
    '词条悬浮提示的基础说明文本。', [S_44012, S_44001]));
  A.push(F('词条', 'detail explain', '词条详细说明', '[detail explain]', '字符串引用', '字符串表 <33::...>', '`<33::R_44012_detail_explain>`', 'yes', 'yes', 'no', '自定义史诗词条',
    '词条详细说明文本。', [S_44012, S_44001]));
  A.push(F('词条', 'skill attack data rate', '技能攻击力', '[combat info] → [skill attack data rate]', '三整数：等级起 等级止 数值', 'R_44001: 15 15 5 → 15 级技能 +5%', '15 15 5', 'yes', 'yes', 'unknown', '自定义史诗词条',
    '技能攻击力百分比。R_44001~R_44011 同时带技能范围，5% 为定值；第 3 个数是百分比。', [S_44001]));
  A.push(F('词条', 'skill scale data', '技能范围', '[skill data up] → [skill scale data]', '整数 + `%` + 数值', '0 % 15 → 技能范围 +15%', '0 `%` 15', 'yes', 'yes', 'unknown', '自定义史诗词条',
    '技能范围百分比。与 [skill attack data rate] 同属 R_44001 复合词条。', [S_44001]));
  A.push(F('词条', 'skill level up rate', '技能等级提升', '[combat info] → [skill level up rate]', '成对：等级 等级 数值', '80 80 3 95 95 3', '80 80 3', 'yes', 'yes', 'unknown', '自定义史诗词条',
    '按技能等级段加技能等级。R_50134 给 80/95 级主动技能 +3。', [S_44001]));
  A.push(F('词条', 'skill bonus rate', '技能伤害', '[combat info] → [skill bonus rate]', '整数', '百分比', '10', 'yes', 'yes', 'unknown', '自定义史诗词条',
    '技能伤害百分比。P_505 常用。', [S_P3]));
  A.push(F('词条', 'active status damage', '异常状态伤害', '[active status damage]', 'token + 整数', '`bleeding 30` / `poison 30` 等', 'bleeding 30', 'yes', 'yes', 'unknown', '自定义史诗词条',
    '直接提升指定异常状态伤害。R_50135 出血 30%、R_50138 中毒 30%。', [S_44012]));
  A.push(F('词条', 'bleeding resistance', '出血抗性', '[bleeding resistance]', '整数', '可负', '200', 'yes', 'yes', 'unknown', '自定义史诗词条',
    '出血抗性。常与 [active status damage] bleeding 同文件出现。', [S_44012]));
  A.push(F('词条', 'poison resistance', '中毒抗性', '[poison resistance]', '整数', '可负', '200', 'yes', 'yes', 'unknown', '自定义史诗词条',
    '中毒抗性。', [S_44012]));
  A.push(F('词条', 'equipment damage', '攻击强化', '[equipment damage]', '整数或等级表', '2860（110 级块 / L=60）', '2860', 'yes', 'yes', 'unknown', '自定义史诗词条',
    '词条侧攻击强化。R_44012 的 2860 是 [combat info] 摘要，实际随 option 等级变化取 inline [level info]。', [S_44012]));
  A.push(F('词条', 'attack speed', '攻击速度', '[attack speed]', '整数', '可负', '80', 'yes', 'yes', 'unknown', '自定义史诗词条',
    '词条攻速。40008 同时给攻速 80 + 施放 120。', [S_P3]));
  A.push(F('词条', 'cast speed', '施放速度', '[cast speed]', '整数', '可负', '120', 'yes', 'yes', 'unknown', '自定义史诗词条',
    '词条施放速度。', [S_P3]));
  A.push(F('词条', 'move speed', '移动速度', '[move speed]', '整数', '可负', '80', 'yes', 'yes', 'unknown', '自定义史诗词条',
    '词条移动速度。40009 给移速 80。', []));
  A.push(F('词条', 'skill cooltime reduce', '冷却时间减少', '[skill cooltime reduce]', '整数', '可负；PVF 原值，面板换算未标定', '-10 / -15', 'yes', 'yes', 'unknown', '自定义史诗词条',
    '冷却缩减。P_127 腰带 -10、P_68 下装 -15。负号与面板百分比的对应需实机标定。', []));
  A.push(F('词条', 'skill cooltime reduce rate', '冷却缩减率表', '[skill cooltime reduce rate]', '区间表', '如 15 35 -9.10', '15 35 -9.10', 'yes', 'yes', 'unknown', '自定义史诗词条',
    '区间型冷却缩减表，按等级解读。', []));
  A.push(F('词条', 'stat by condition', '条件属性', '[stat by condition]', '属性名 + 运算符 + 单位 + 数值', '`physical attack` `%` 5', '`all elemental attack` `+` 30', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    'then 块内的条件属性。117020126 用它给技能攻击 48%、物攻/魔攻 5%、附加伤害 50%、全属强 30。', [S_CBOW]));
  A.push(F('词条', 'unique stat by condition', '条件唯一属性', '[unique stat by condition]', '整数 + 属性名 + 单位 + 数值', '0 `skill attack bonus rate` `%` 4', '0 `skill attack bonus rate` `%` 4', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    'then 块内的条件唯一属性。第一个 0 的含义未取证。', [S_SHOULDER]));
  A.push(F('词条', 'appendage to table value', '附加物映射到表值', '[appendage to table value]', 'appendage id + 列号', '5122 0', '5122 0', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '把 appendage 映射到等级表列值。R_44012 用它在出血层数间切换 5122 的档位。', [S_44012]));
  A.push(F('词条', 'temporary type buff', '临时类型 Buff', '[temporary type buff]', '开关/块', '出现即生效', '—', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    'then 块内声明临时 Buff 载体。', [S_44012]));

  /* ========== 特殊属性 if/then ========== */
  A.push(F('条件', 'if', '条件块开始', '[if]', '闭合块', '条件成立时执行 then', '—', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '条件块。块内可写 [time]、[stat change]、[my appendage count]、[not my appendage] 等条件。', [S_44012, S_CBOW]));
  A.push(F('条件', 'then', '结果块开始', '[then]', '闭合块', '条件成立后执行', '—', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '结果块。块内写 [target]、[appendage]、[stat by condition] 等效果。', [S_44012, S_CBOW]));
  A.push(F('条件', 'time', '时间参数', '[if] → [time]', '三个整数', '实测 500 1 0 / 100 1 0 / 500 1 500', '500 1 0', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '条件的时间参数。三个数的完整语义未取证（第 1 个常见为毫秒），不要按固定含义硬解。', [S_44012]));
  A.push(F('条件', 'target', '作用目标', '[then] → [target]', '反引号 token + 整数', '`myself` / `all enemy` / `party` + -1 或范围', '`myself` -1', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '效果作用目标。整数可能是范围/参数，-1 常见为默认。', [S_44012]));
  A.push(F('条件', 'target has activestatus on', '目标处于异常状态', '[if] → [target has activestatus on]', '整数 + 反引号状态名', '1 `bleeding`', '1 `bleeding`', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '条件：目标身上有指定异常状态时触发。R_44012 用出血状态叠层。', [S_44012]));
  A.push(F('条件', 'target hasn\'t activestatus on', '目标未处于异常状态', '[if] → [target hasn\'t activestatus on]', '整数 + 反引号状态名', '1 `bleeding`', '1 `bleeding`', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '条件：目标身上没有指定异常状态时触发。', [S_44012]));
  A.push(F('条件', 'target appendage count', '目标附加物层数', '[if] → [target appendage count]', '目标 + 参数 + 比较符 + appendage id + 数值', '`myself` -1 `>=` 5122 2', '`myself` -1 `>=` 5122 2', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '条件：目标身上指定 appendage 的层数比较。', [S_44012]));
  A.push(F('条件', 'target distance', '目标距离', '[if] → [target distance]', '比较符 + 数值', '`>` 99999', '`>` 99999', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '条件：目标距离比较。R_44012 用 `>` 99999 移除超出范围的层数。', [S_44012]));
  A.push(F('条件', 'my appendage count', '自身附加物层数', '[if] → [my appendage count]', 'appendage id + 数值', '5121 1', '5121 1', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '条件：自身指定 appendage 的层数。', [S_44012]));
  A.push(F('条件', 'not my appendage', '自身没有附加物', '[if] → [not my appendage]', 'appendage id', '5119', '5119', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '条件：自身没有指定 appendage 时触发。', [S_44012]));
  A.push(F('条件', 'appendage', '附加物', '[then] → [appendage]', 'appendage id', '5119 / 5120 / 1413', '5119', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '给目标附加指定 appendage。具体 appendage 定义在 appendage 文件，本页未展开。', [S_44012, S_CBOW]));
  A.push(F('条件', 'remove appendage', '移除附加物', '[then] → [remove appendage]', 'appendage id', '5122', '5122', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '移除指定 appendage。', [S_44012]));
  A.push(F('条件', 'remove appendage count', '移除附加物层数', '[then] → [remove appendage count]', 'appendage id + 数量', '5122 1', '5122 1', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '按层数移除指定 appendage。', [S_44012]));
  A.push(F('条件', 'remove appendage by append me', '按附加来源移除', '[then] → [remove appendage by append me]', 'appendage id', '5120', '5120', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '移除由本装备附加的指定 appendage。', [S_44012]));
  A.push(F('条件', 'equipment duration', '装备效果持续时间', '[then] → [equipment duration]', '整数', '毫秒；0 常见为即时/无持续', '0 / 15000', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    'then 效果的持续时间。', [S_44012, S_CBOW]));
  A.push(F('条件', 'check count appendage', '检查附加物计数', '[if] → [check count appendage]', '参数块', '计数检查', '—', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '条件型 appendage 计数检查。本包样例未命中。', []));
  A.push(F('条件', 'check have new random option index', '检查四槽词条索引', '[if] → [check have new random option index]', '索引/参数', '检查是否拥有指定词条', '—', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '检查装备是否拥有指定四槽词条。本包样例未命中。', []));
  A.push(F('条件', 'remove parameter action', '移除参数动作', '[then] → [remove parameter action]', '参数', '移除/禁用某参数', '—', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '条件触发的参数移除动作。本包样例未命中。', []));
  A.push(F('条件', 'sum of all skill scale', '技能范围总和', '[if] → [sum of all skill scale]', '数值', '技能范围合计', '—', 'yes', 'yes', 'unknown', '特殊属性（if/then）',
    '按技能范围总和触发。本包样例未命中。', []));

  /* ========== 词条槽位机制 ========== */
  A.push(F('槽位', 'create random option', '四槽声明', '[create random option]', '三元组：槽号 组号 optionId', '槽号 1..4；组号 -1 或 1..68/99/100；optionId -1 或 newrandomoption.lst id', '1 100 -1', 'yes', 'yes', 'unknown', '词条槽位机制',
    '每个 [create random option] 声明一个槽。写法 `N G -1` = 槽 N 从组 G 随机；`N -1 X` = 槽 N 固定为词条 X。组号 >=1 时第三字段必为 -1，两者不混用。槽数=行数。', [S_EQU]));
  A.push(F('槽位', 'random option', '魔法封印声明', '[random option]', '0/1', '0 或 1', '1', 'yes', 'yes', 'unknown', '词条槽位机制',
    '魔法封印（3 槽、1 字节 id、记录 +60..75）。与 [create random option] 是两套系统，原生互斥，不能共用一个模板。', []));
  A.push(F('槽位', 'random option level info index', '等级表索引', '[random option level info index]', '四个整数', '`a b c d`；常见 a==c，形如伤害表(组 a,列 b)+buff 表(组 c,列 d)', '2 8 2 10 / 2 8 2 8 / 1 1 1 1', 'yes', 'yes', 'unknown', '词条槽位机制',
    '指向全局等级表的索引。注意：P4 取证已反证「全局表直接决定显示值」的假设，缩放是 option 私有量；本页仅如实展示索引，不拿它硬算。', [S_44012, S_40001]));
  A.push(F('槽位', 'specific random option level info', '词条内联等级表', '[specific random option level info]', '闭合块', '块内 [level info count] + 多个 [level info]', '—', 'yes', 'yes', 'unknown', '词条槽位机制',
    '该词条自己的 1..100 级数值表。有这张表才能按 option 等级算出显示值。', [S_44012]));
  A.push(F('槽位', 'level info count', '每档数值个数', '[specific random option level info] → [level info count]', '整数', '实测 1/2/5/10', '5', 'yes', 'yes', 'unknown', '词条槽位机制',
    '每行 option 等级后面跟几个数值。count=5 的 23 个词条 5 列全同值，是占位/同值而非 5 档。', [S_44012]));
  A.push(F('槽位', 'level info', '等级数值行', '[specific random option level info] → [level info]', '块首装备等级 + 100 行「option 等级 + N 个数值」', '块首 0/110；行首 1..100', '110 1 2040 … 60 2860 …', 'yes', 'yes', 'unknown', '词条槽位机制',
    '块首是装备等级（本包只有 0/110 两块），行首是 option 等级 1..100。115 级装备取 110 块，不做插值（无 115 行）。', [S_44012]));
  A.push(F('槽位', 'parameter', '词条参数块', '[parameter]', '闭合块', '固定值或条件效果', '—', 'yes', 'yes', 'no', '词条槽位机制',
    '词条效果容器。没有 inline 等级表的词条，数值就平铺在这里或 [combat info]。', [S_44001, S_40001]));
  A.push(F('槽位', 'combat info', '战斗摘要', '[combat info]', '闭合块', '静态摘要', '—', 'yes', 'yes', 'unknown', '词条槽位机制',
    '静态摘要，不是全量转储；有 inline 表的词条，[combat info] 常等于「装备等级 110 / option 等级 60」的取值。', [S_44012, S_44001]));
  A.push(F('槽位', 'appendage', '附加物 id', '[then] → [appendage]', '整数', 'appendage 定义 id', '5119 / 1413', 'yes', 'yes', 'unknown', '词条槽位机制',
    '词条/装备效果挂载的 appendage。具体数值在 appendage 文件，本页未展开。', [S_44012]));

  window.EQU_FIELD_DICT = A;
})();
