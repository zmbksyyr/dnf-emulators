// 与旧路由共享功能定义。中文别名用于导航搜索。
(() => {
    "use strict";
    const groups = [
        ["people","角色与任务",["overview","quests","mercenary","wedding","save-values"]],
        ["items","资产与装备",["stackables","equip-options","wardrobe","market"]],
        ["dungeon","副本与周常",["dungeon-rules","weiyang","raid-progress","premiums","drop-rates","clears","pickup-announce"]],
        ["server","全服管理",["account-manager","item-query","gifts","event-center","guild-hall","channel-manager","assist","self-loop","hot-update","auction-bot"]]
    ];
    const aliases = {
        overview:"金币 点券 等级 经验 SP TP 疲劳 转职 觉醒 背包 仓库 金库 装备 道具 删除 模拟 网格 列表",
        cargo:"金库 账号仓库", stackables:"时装 发送 发信 代码 道具 物品 礼盒 材料 批量 预设 收藏 装备 武器 套装 增幅 锻造 邮件 发放",
        mail:"邮箱 邮件管理", "event-center":"特权 活动中心", "drop-rates":"爆率 疲劳",
        premiums:"黑钻 优享礼遇 霸王 达人 成长 晶之契约 魔王 自动修理 续期",
        "raid-progress":"团本", "dungeon-rules":"解锁", wardrobe:"时装 试衣", market:"拍卖行", "self-loop":"兑换 点券 金币 货架 流水 冻结",
        "account-manager":"账号 角色 UID CID 点券 等级 职业 在线",
        "item-query":"道具查询 全服道具 物品查询 金币查询 背包 仓库 穿戴 账号金库 邮件附件 持有数量",
        "hot-update":"热更新 出售价 成功率 史诗掉率 智慧引导 圣者遗物箱 遗物箱 奖励 概率 道具 改库",
        "auction-bot":"拍卖行机器人 机器人 自动补货 回收 一键下架 上架 参考价 倍率 调价 经济",
        "channel-manager":"频道管理 频道 线路 分线 开放 关闭 服务器",
        "pickup-announce":"拾取播报 拾取 喇叭 公告 史诗 传说 神器 神话 物品链接 播报 奖励"
    };
    window.GmNavigation = {groups, aliases, contextual: ["cargo","mail"]};
})();
