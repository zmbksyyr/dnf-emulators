# 功能与验收状态 · 商城、礼盒与特殊资产

> 返回索引：[Features.md](Features.md)

| 功能ID | 用例 | 代码入口 | 公共自动验证范围 | 当前候选客户端UI |
| --- | --- | --- | --- | --- |
| AVATAR-COMPOUND | 普通、黄金、巨匠、稀有克隆与原生钻石装扮合成 | [合同及PVF前置条件](Modules/SpecialAssets-02.md#装扮合成器99) | 自动回归与原分支游戏验收 | 新发布组合UI待验收 |
| AVATAR-ABSOLUTE | 指定套装部位与追忆合成 | [合同](Modules/SpecialAssets-02.md#指定套装部位合成1113与追忆合成99) | 自动回归与PVF | 新发布组合UI待验收 |
| AVATAR-UNIQUE | 神器升级、合成与账号能量 | [合同](Modules/SpecialAssets-03.md#神器装扮制作1787) | 自动回归与PVF | 原生10B ACK与权威背包；按钮初始化和结果预览兼容暂不纳入 |
| AVATAR-DYE | 单色染色剂/洗色剂购买与C490使用，保持装扮完整身份 | LocalAvatarDye；[合同](Modules/SpecialAssets-01.md#装扮染色) | 70商城SKU/176来源解析、grade与颜色校验、SQLite回滚/未知提交/重连和真实TCP | NOT_OBSERVED；第二颜色层非0的目标未接入 |
| CASH-AVATAR-PERIOD | 7天、30天和永久装扮按原型号售价取得，原生重复能力块与缺省none选项 | LocalCashAvatar；[合同](Modules/Commerce-01.md#时装购买与固定期限) | 全量资源、一次冻结期限、混合购物车原子性、重放/重连及TCP | NOT_OBSERVED；未新增到期自动删除任务 |
| PET-HATCH | 永久宠物蛋按PVF输出映射孵化，保留完整实例身份 | LocalPetHatch；[合同](Modules/SpecialAssets-02.md#宠物蛋孵化102) | 实际PVF映射、SQLite回滚、TCP包序与冷重连 | NOT_OBSERVED；喂食改名另行接入 |
| SPECIAL-ASSETS | 时装、宠物和宠物装备的完整实例移动与投影 | LocalSpecialAssets；[合同](Modules/SpecialAssets.md) | 独立原生详情、事务序号、真实SQLite/TCP与重载 | NOT_OBSERVED |
| COMMERCE | NPC金币/静态材料及共用栏货币购买、角色/账号日周月永久限购、销售、普通分解、CERA与已核实金币购物车、优惠券26/79/80；完整礼盒、装扮、宠物及容量服务 | LocalCommerce；[合同](Modules/Commerce.md) | 费用、优惠券、限购及完整产物共同提交；资源、SQLite回滚、真实TCP、重放与冷重连 | NOT_OBSERVED；具体支持边界见模块文档，未宣称全部商城功能完成 |
| GIFT-BOX-USE | PVF固定510、自选与随机160；普通/时装/宠物/宠物装备/钱包混合奖励，冷却、限次及完整期限；装备获取标记及禁分解限制；售价与NPC购买材料不重复收取；未闭合改造和契约服务仍拒绝 | LocalGiftBoxRules/LocalPvfGiftBoxCatalog；[合同与全库边界](Modules/Commerce-03.md#pvf-固定礼盒与普通自选礼盒) | 独立协议、真实TCP、SQLite回滚/重连、随机抽前资格和容量预检、全礼盒候选矩阵与真实装备盒 | NOT_OBSERVED；资源工厂覆盖不等于所有盒子或客户端已验收 |
| PLAYER-MAIL | 同账号跨角色寄信、邮费/额度/资格、邮箱展示/管理/未读、附件自动合堆 | LocalPlayerMail/LocalMailbox；[合同](Modules/Mailbox.md) | 双角色共同事务、历史ID与UID、独立协议/真实TCP、回滚、重连和未知COMMIT恢复 | NOT_OBSERVED；由用户验收寄信、分页、提示和领取 |
| AVATAR-BOX-620 | 金秋九件套及资源声明的八件克隆套装、光环、武器装扮自选；保留属性、孔位及完整实例 | LocalAvatarBox/LocalGiftSpecialRewards；[商城](Modules/Commerce-04.md#金秋装扮套装自选领取) | 通用160向量、实际PVF、SQL回滚、容量拒绝、重放与重连UID/detail | NOT_OBSERVED；选择窗口、穿戴及属性由用户验收 |
