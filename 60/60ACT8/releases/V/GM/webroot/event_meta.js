/* 1227ACT8开源（发布版V）：ACT8 GM 活动开关台元数据（纯静态数据；23 项原版活动归 7 个模块）
 * 只收录本版保留的 23 项 ACT8 原版游戏活动（id 与 Edition.VanillaActivities 一致），不含 105度魔改活动。
 * 每项包含：cat 模块 key、one ≤30 字一句话、chip 默认当前值（参数类活动由页面按实时 parameter1 计算覆盖）。
 * 原文 effect_text 不在这里删改：页面「展开明细」始终读取 /api/events 返回的完整原文。
 */
window.EV2_META = {
  version: '2026-12-28-V',
  modules: [
    { key: 'growth', name: '成长经验', desc: '等级、经验、疲劳与角色福利', img: '/ev2_img/ic_growth.jpg' },
    { key: 'cash', name: '商城消费', desc: '商城返利与黄金翻牌', img: '/ev2_img/ic_cash.jpg' },
    { key: 'drop', name: '掉落装备', desc: '物品掉落率提升', img: '/ev2_img/ic_drop.jpg' },
    { key: 'social', name: '社交组队', desc: '组队经验、公会与圣职者组队', img: '/ev2_img/ic_social.jpg' },
    { key: 'world', name: '全服事件', desc: '每日复活币福利', img: '/ev2_img/ic_world.jpg' },
    { key: 'dungeon', name: '副本玩法', desc: '疲劳、副本怪物与塔胜点', img: '/ev2_img/ic_dungeon.jpg' },
    { key: 'pvp', name: 'PVP 竞技', desc: '决斗场胜点与决斗经验', img: '/ev2_img/ic_pvp.jpg' }
  ],
  events: {
    1:  { cat: 'dungeon', one: '进入副本不消耗疲劳值，经验照常结算', chip: '不耗疲劳' },
    2:  { cat: 'growth',  one: '全角色最大疲劳值 +参数（默认 156）', chip: '' },
    3:  { cat: 'growth',  one: '击杀 / 通关经验 +参数%（默认 100%）', chip: '' },
    4:  { cat: 'growth',  one: '每日免费复活币可领至参数个（默认 3）', chip: '' },
    5:  { cat: 'growth',  one: '新建角色赠复活币×参数 + 10,000 金币', chip: '' },
    6:  { cat: 'growth',  one: '指定频道内通关经验 +参数%（默认 20%）', chip: '' },
    7:  { cat: 'drop',    one: '掉落判定概率 ×参数（默认 1 倍）', chip: '' },
    8:  { cat: 'pvp',     one: '决斗场胜利额外 +参数 胜点（默认 2）', chip: '' },
    10: { cat: 'dungeon', one: '网吧用户进入地下城不消耗疲劳值', chip: '不耗疲劳' },
    13: { cat: 'world',   one: '每日免费复活币可领至参数个（继续投币）', chip: '' },
    15: { cat: 'growth',  one: '累计疲劳触发阶段经验加成（燃烧疲劳）', chip: '燃烧' },
    17: { cat: 'cash',    one: '点券商城消费按参数% 返还点券（默认 5%）', chip: '' },
    19: { cat: 'cash',    one: '通关结算的黄金翻牌免费', chip: '免费翻牌' },
    25: { cat: 'social',  one: '2 人及以上组队时经验 +参数%（默认 20%）', chip: '' },
    32: { cat: 'pvp',     one: '决斗场胜利额外 +参数 胜点（默认 1）', chip: '' },
    33: { cat: 'social',  one: '通关发放的公会经验 +参数%（默认 50%）', chip: '' },
    36: { cat: 'dungeon', one: '副本房间随机乱入黄金哥布林', chip: '乱入' },
    38: { cat: 'social',  one: '创建公会手续费为 0 金币', chip: '免费' },
    39: { cat: 'dungeon', one: '死亡之塔 / 迷妄之塔胜点 +参数%（默认 50%）', chip: '' },
    40: { cat: 'growth',  one: '通关经验的 COF 指数惩罚减免 参数%（默认 50%）', chip: '' },
    41: { cat: 'growth',  one: '当日指定职业角色消耗疲劳分阶段领奖', chip: '' },
    42: { cat: 'pvp',     one: '决斗场胜利的决斗经验 +参数%（默认 50%）', chip: '' },
    53: { cat: 'social',  one: '队伍中有圣职者时经验 +参数%（默认 20%）', chip: '' }
  }
};
