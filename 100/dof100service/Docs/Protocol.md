# 协议与证据

[冒险团、佣兵和攻坚队准备区](Protocols/AdventureRaid.md)记录资料、招募、兑换、建团和离队的请求及回包顺序。

## 分篇索引

> 原文按主题拆为以下各篇，每篇不超过 30KB；点击小节直接打开所在篇。

| 小节 | 所在篇 |
| --- | --- |
| [每日签到·再次相逢2586](Protocol-01.md#每日签到再次相逢2586) | [01](Protocol-01.md) |
| [徽章合成256](Protocol-01.md#徽章合成256) | [01](Protocol-01.md) |
| [升级券410](Protocol-01.md#升级券410) | [01](Protocol-01.md) |
| [技能类型切换260与角色资格投影](Protocol-01.md#技能类型切换260与角色资格投影) | [01](Protocol-01.md) |
| [角色栏容量](Protocol-01.md#角色栏容量) | [01](Protocol-01.md) |
| [装扮期限字段](Protocol-01.md#装扮期限字段) | [01](Protocol-01.md) |
| [背包获取与原生分类提示](Protocol-01.md#背包获取与原生分类提示) | [01](Protocol-01.md) |
| [任务领取34失败提示](Protocol-01.md#任务领取34失败提示) | [01](Protocol-01.md) |
| [攻击类型转换恢复](Protocol-01.md#攻击类型转换恢复) | [01](Protocol-01.md) |
| [技能操作指令331](Protocol-01.md#技能操作指令331) | [01](Protocol-01.md) |
| [技能操作指令锁定439/376](Protocol-01.md#技能操作指令锁定439376) | [01](Protocol-01.md) |
| [瞬间移动药剂237](Protocol-01.md#瞬间移动药剂237) | [01](Protocol-01.md) |
| [无色技能耗材18](Protocol-01.md#无色技能耗材18) | [01](Protocol-01.md) |
| [普通背包丢弃18](Protocol-01.md#普通背包丢弃18) | [01](Protocol-01.md) |
| [直升100胶囊507/action193](Protocol-01.md#直升100胶囊507action193) | [01](Protocol-01.md) |
| [疲劳恢复507/action58](Protocol-01.md#疲劳恢复507action58) | [01](Protocol-01.md) |
| [任务完成券507与预检1422](Protocol-02.md#任务完成券507与预检1422) | [02](Protocol-02.md) |
| [礼盒使用160与510](Protocol-02.md#礼盒使用160与510) | [02](Protocol-02.md) |
| [证据边界](Protocol-02.md#证据边界) | [02](Protocol-02.md) |
| [原生请求体补齐与解析探针](Protocol-02.md#原生请求体补齐与解析探针) | [02](Protocol-02.md) |
| [原生请求体补齐与解析探针](Protocol-02.md#原生请求体补齐与解析探针-1) | [02](Protocol-02.md) |
| [物品锁设置267与705](Protocol-02.md#物品锁设置267与705) | [02](Protocol-02.md) |
| [物品栏排列20](Protocol-03.md#物品栏排列20) | [03](Protocol-03.md) |
| [普通恢复药剂44](Protocol-03.md#普通恢复药剂44) | [03](Protocol-03.md) |
| [装备打造80、1734、430与272](Protocol-03.md#装备打造801734430与272) | [03](Protocol-03.md) |
| [NPC装备修理23](Protocol-03.md#npc装备修理23) | [03](Protocol-03.md) |
| [魔法封印393](Protocol-03.md#魔法封印393) | [03](Protocol-03.md) |
| [米娅通讯器507](Protocol-03.md#米娅通讯器507) | [03](Protocol-03.md) |
| [装扮属性调整451与成功提示](Protocol-03.md#装扮属性调整451与成功提示) | [03](Protocol-03.md) |
| [装扮属性自选礼盒160](Protocol-03.md#装扮属性自选礼盒160) | [03](Protocol-03.md) |
| [装扮染色490](Protocol-03.md#装扮染色490) | [03](Protocol-03.md) |
| [宠物孵化102](Protocol-03.md#宠物孵化102) | [03](Protocol-03.md) |
| [探险记商城已购状态](Protocol-04.md#探险记商城已购状态) | [04](Protocol-04.md) |
| [变身书44、形态211与取消212](Protocol-04.md#变身书44形态211与取消212) | [04](Protocol-04.md) |
| [装扮合成99](Protocol-04.md#装扮合成99) | [04](Protocol-04.md) |
| [指定部位装扮合成1113](Protocol-04.md#指定部位装扮合成1113) | [04](Protocol-04.md) |
| [神器装扮制作1787与能量1929](Protocol-04.md#神器装扮制作1787与能量1929) | [04](Protocol-04.md) |
| [装扮镶孔206](Protocol-04.md#装扮镶孔206) | [04](Protocol-04.md) |
| [宠物台词与支援引导](Protocol-04.md#宠物台词与支援引导) | [04](Protocol-04.md) |
| [克隆装扮穿戴19](Protocol-04.md#克隆装扮穿戴19) | [04](Protocol-04.md) |
| [克隆装扮升级券507/action65](Protocol-04.md#克隆装扮升级券507action65) | [04](Protocol-04.md) |
| [装扮分解202](Protocol-04.md#装扮分解202) | [04](Protocol-04.md) |
| [原生经验书30](Protocol-04.md#原生经验书30) | [04](Protocol-04.md) |
| [神器装扮城镇动作1786与完整角色头](Protocol-05.md#神器装扮城镇动作1786与完整角色头) | [05](Protocol-05.md) |
| [流浪武士副武器24](Protocol-05.md#流浪武士副武器24) | [05](Protocol-05.md) |
| [BUFF强化登记1421/1360/1361](Protocol-05.md#buff强化登记142113601361) | [05](Protocol-05.md) |
| [2026-12-18 原生请求与登录推送复核](Protocol-05.md#2026-12-18-原生请求与登录推送复核) | [05](Protocol-05.md) |
