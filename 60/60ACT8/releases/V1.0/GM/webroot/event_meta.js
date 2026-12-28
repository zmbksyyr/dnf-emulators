/* s265 / EV2：ACT8 GM 活动开关台元数据（纯静态数据，不碰接口；51 项活动归 7 个模块）
 * 每项包含：cat 模块 key、one ≤30 字一句话、chip 默认当前值（参数类活动由页面按实时 parameter1 计算覆盖）。
 * 原文 effect_text 不在这里删改：页面「展开明细」始终读取 /api/events 返回的完整原文。
 */
window.EV2_META = {
  version: '2026-12-25',
  modules: [
    { key: 'growth', name: '成长经验', desc: '等级、经验、疲劳与新手礼', img: '/ev2_img/ic_growth.jpg' },
    { key: 'cash', name: '商城消费', desc: '商城、点券、罐子与抽奖', img: '/ev2_img/ic_cash.jpg' },
    { key: 'drop', name: '掉落装备', desc: '爆率、品质、强化与天空套', img: '/ev2_img/ic_drop.jpg' },
    { key: 'social', name: '社交组队', desc: '组队、师徒、公会与好友', img: '/ev2_img/ic_social.jpg' },
    { key: 'world', name: '全服事件', desc: '抽奖、限时竞逐与属性赋能', img: '/ev2_img/ic_world.jpg' },
    { key: 'dungeon', name: '副本玩法', desc: '疲劳、深渊、塔与副本规则', img: '/ev2_img/ic_dungeon.jpg' },
    { key: 'pvp', name: 'PVP 竞技', desc: '决斗场胜点与街头规则', img: '/ev2_img/ic_pvp.jpg' }
  ],
  events: {
    2:  { cat: 'growth',  one: '提高全角色最大疲劳值上限', chip: '' },
    3:  { cat: 'growth',  one: '击杀与通关经验按百分比加成', chip: '' },
    4:  { cat: 'growth',  one: '每天免费领复活币并提高持有上限', chip: '' },
    5:  { cat: 'growth',  one: '新建角色登录时邮件收到赠送物品', chip: '' },
    6:  { cat: 'growth',  one: '指定频道通关获得经验加成', chip: '' },
    15: { cat: 'growth',  one: '累计疲劳触发阶段经验加成', chip: '常驻' },
    30: { cat: 'growth',  one: '达到目标等级、转职或觉醒时发邮件奖励', chip: '' },
    40: { cat: 'growth',  one: '降低通关经验的 COF 指数惩罚', chip: '' },
    41: { cat: 'growth',  one: '当日职业（可填 1/2 多职业）消耗疲劳领阶段奖励', chip: '' },
    43: { cat: 'growth',  one: '暗夜使者每升 N 级领金币、点券与装备', chip: '' },
    73: { cat: 'growth',  one: '限时累计完成指定任务领金币点券', chip: '' },
    102:{ cat: 'growth',  one: '通关时抑制经验道具的额外加成', chip: '常驻' },

    12: { cat: 'cash',    one: '开启罐类道具时每次额外多抽', chip: '' },
    17: { cat: 'cash',    one: '点券商城消费按比例返还点券', chip: '' },
    19: { cat: 'cash',    one: '通关黄金翻牌免费，不花金币', chip: '免费' },
    29: { cat: 'cash',    one: '被拉黑按层数扣属性并加交易手续费', chip: '' },
    49: { cat: 'cash',    one: '每买 2 件高级时装送 1 张兑换券', chip: '' },
    52: { cat: 'cash',    one: '每消耗 20 个魔锤送 5 个炽星魔盒', chip: '' },
    57: { cat: 'cash',    one: '调整拍卖押金、手续费与商城折扣', chip: '' },
    71: { cat: 'cash',    one: '限时在线领随机 COS 变装玩具', chip: '' },
    72: { cat: 'cash',    one: '每消耗疲劳领五色首饰袖珍罐各 1 个', chip: '' },

    7:  { cat: 'drop',    one: '按倍率提高全局物品掉落概率', chip: '' },
    56: { cat: 'drop',    one: '拾取神器卡片随机得装备强化券', chip: '' },
    58: { cat: 'drop',    one: '击杀指定怪物额外掉落指定物品', chip: '' },
    59: { cat: 'drop',    one: '调整全服装扮合成出稀有装扮的概率', chip: '' },
    60: { cat: 'drop',    one: '调整全服普通强化的成功概率', chip: '' },
    64: { cat: 'drop',    one: '调整普通副本六品质装备爆率', chip: '' },
    65: { cat: 'drop',    one: '调整深渊派对六品质装备爆率', chip: '' },
    77: { cat: 'drop',    one: '全服掉落率加成，可与其他活动叠加', chip: '' },

    16: { cat: 'social',  one: '与好友或公会成员组队通关领奖励', chip: '' },
    24: { cat: 'social',  one: '结为师徒发装备金币，解除师徒双方付费', chip: '' },
    25: { cat: 'social',  one: '2 人及以上组队时获得经验加成', chip: '' },
    33: { cat: 'social',  one: '通关时获得额外公会经验', chip: '' },
    38: { cat: 'social',  one: '创建公会手续费降为 0 金币', chip: '免费' },
    53: { cat: 'social',  one: '队伍中有圣职者时获得经验加成', chip: '' },
    54: { cat: 'social',  one: '队伍中有女性职业时获得经验加成', chip: '' },
    75: { cat: 'social',  one: '队伍男女搭配时获得经验加成', chip: '' },

    13: { cat: 'world',   one: '每天登录进游戏赠送点券', chip: '' },
    66: { cat: 'world',   one: '限时 2 小时：买骑士币助威，按战绩分金币', chip: '专属配置' },
    67: { cat: 'world',   one: '按频道为 14 项角色属性赋能', chip: '' },
    69: { cat: 'world',   one: '每隔 N 分钟从在线角色中抽幸运儿发奖', chip: '' },
    70: { cat: 'world',   one: '每隔 N 分钟给在线玩家发 APC 人偶', chip: '' },
    76: { cat: 'world',   one: '在赛丽亚房间在线满 N 分钟送六色晶块', chip: '' },

    1:  { cat: 'dungeon', one: '进入副本不消耗疲劳值', chip: '常驻' },
    10: { cat: 'dungeon', one: '开放 10 张地下城深渊派对，收 20 万金币', chip: '20 万/次' },
    36: { cat: 'dungeon', one: '副本房间随机乱入黄金哥布林', chip: '乱入' },
    39: { cat: 'dungeon', one: '通关死亡之塔、迷妄之塔获胜点加成', chip: '' },
    74: { cat: 'dungeon', one: '通关黄金翻牌触发双倍金币', chip: '' },

    8:  { cat: 'pvp',     one: '决斗场胜利额外获得胜点', chip: '' },
    32: { cat: 'pvp',     one: '决斗场胜利额外获得胜点', chip: '' },
    42: { cat: 'pvp',     one: '决斗场胜利获得决斗经验加成', chip: '' }
  }
};