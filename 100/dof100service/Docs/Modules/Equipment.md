# 已保存普通武器的装备投影

当前范围为一把已配备的普通、无强化武器：数据库读取、角色列表外观、城镇Mode0/Mode3，以及副本完整Mode1均读取同一个角色快照。没有默认发放行为，也未接入背包、穿脱请求19、商店、强化、耐久消耗或完整战斗属性计算。

入口：[LocalEquippedWeapon](../../Server/Next/src/Serve100.Game/LocalEquippedWeapon.cs)、[角色存储](../../Server/Next/src/Serve100.Infrastructure/Storage/SqliteStateStore.LocalEntry.cs)、[Host角色适配](../../Server/Next/src/Serve100.Host/LocalEntryModule.cs)、[装备字节](../../Server/Next/src/Serve100.Protocol/LocalEntryPackets.cs)。

## 保存与读取

`local_equipped_weapons`按character_id保留一把武器，并保存独立instance_id、template_id、quality_seed、耐久上限/当前耐久、最低等级、职业mask及物品脚本hash。原生Actor武器槽为12，本表仅表示这一槽；不能把旧服务端内部槽11直接当作线上槽。

初始化在原有角色结构事务内创建装备表，保留原角色和返回点。角色与武器在同一读取事务中成为一个不可变LocalCharacter，由既有账号owner、epoch和revision管理。读取拒绝不合职业/等级的存档；位置保存只更新原位置字段，不移除或重新创建武器。替换登录、断线或正常重启后读回原实例。

当前没有在线发放接口。维护存档须正常停服、确认账号owner已释放、备份完整数据目录，然后验证服务端PVF的物品定义，并在同一事务内维护角色revision和装备记录。不得在线直接改表。最低等级、职业mask和资源hash是经资源校验后的保存事实；此阶段没有通用物品目录或任意模板的在线授权规则。更换PVF后需重新验收资源与已有物品兼容性。

## 字节与验证

角色列表和Mode0使用槽12的19字节外观行。Mode1绑定形式不重复创建装备，Mode1完整形式及Mode3包含完整56字节普通穿戴行。穿戴行来自匹配100客户端的33EDC30消费路径，包含所有空条件计数和块长度；它不同于op13/op14的119字节背包物品行。质量种子仅接受1～999999998，不能把未迁移的强化、附魔或其他特殊字段随意填入零字段。

实现入口在LocalEntryPackets的WeaponSummary/WeaponRows；独立条件消费者及原始兼容回放见LocalEntryTests。新增[LocalWeaponTests](../../Server/Next/tests/Serve100.Tests/LocalWeaponTests.cs)验证独立56字节向量、32角色列表边界、旧schema升级保留、失败事务回滚、重复实例/耐久约束、真实TCP城镇/副本/替换登录及重启恢复。basic使用合成物品，不能证明真实武器画面。

2026-10-11匹配客户端已观察物品27601“生锈的武士刀”和27712“屠戮之刃”的穿戴及物攻面板。前者最低3级、耐久45，物品脚本为`equipment/character/swordman/weapon/katana/kat_worn.equ`；后者最低55级、耐久45。对应测试角色的面板物攻分别为30和1504，这些数值仅适用于当次等级、基础属性和资源组合，不能作为任意角色的固定预期。

测试角色的等级与武器通过维护者授权的离线存档操作准备，不是在线发放、升级、经验或职业成长功能。本仓库不包含这些玩家存档；正常新建角色仍为1级且没有武器。特殊出血、条件增伤及全部物品效果没有完整验收，不能由武器显示成功推导其全部属性已实现。首房间普通攻击和伤害压缩的观察范围见[Combat](Combat.md)。实际存档、资源探查和运行诊断保留在私有目录。
