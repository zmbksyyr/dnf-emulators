# PVF 与 NPK 研发接入

## 目录与基线

[resources/pvf-overlay/](resources/pvf-overlay/) 是唯一 PVF 增量来源，按 PVF 内部路径保存 7 份 XUI；已采用最终运行版本覆盖旧研发参考。不要把整个资源目录复制到客户端，也不要把完整参考 HUD 覆盖目标现有功能。客户端摘要与接口见 [DEVELOPMENT.md](DEVELOPMENT.md)。本交付不含完整 Script.pvf 或 PVF CLI。

| PVF 路径（ui/hud/ 下） | 接入方式 |
| --- | --- |
| hud.xui、hud2.xui | 以根 CONTROL 为父容器，按控件 ID65001—65003 语义添加/比对，保留目标其他节点 |
| mainmenuwindowver2.xui | 参考与查重；原生 HUD 已承载入口，不盲目插入第二套菜单按钮 |
| rsfeatures_activity.xui、rsfeatures_keyboard.xui、rsfeatures_stats.xui | 功能面板，同路径已有内容必须比对；异内容停止人工合并 |
| rsfeatures_hudbar.xui | 兼容 HUD 条；历史已知旧版本见 installer/legacy-hudbar.xui，仅已知旧版可按安装器规则替换 |

入口 ID65001=账号统计，65002=每日活跃度，65003=按键连发。ID5099 为隐藏探针，代码用其确认原生 HUD 存在；最终 overlay 保留该节点，但安装器 Merge 只补三个入口，不强行补探针。目标没有探针时须由研发核对行为后适配，不能将“安装成功”推导成 HUD 显示正常。其余控件 ID 见 [keyboard_ids.h](src/keyboard_ids.h)、[panel_ids.h](src/panel_ids.h) 与实际 XUI。

## 磁盘面板与素材

[resources/client/RSFeatures/](resources/client/RSFeatures/) 保留四份磁盘 XUI。代码将 Keyboard/Stats/Activity 挂载到 ui/rs-features；HudBar 在当前初始化中由 PVF 路径加载，磁盘副本仍保留兼容与复核用途。

[resources/client/ImagePacks2/](resources/client/ImagePacks2/) 只含两份新增 NPK：

- sprite_interface_rsfeatures_bottom.NPK：三个入口图标 IMG。
- sprite_interface_privateactivity010.NPK：活跃度及扩展背景 IMG。

本次目标与完整备份中未发现独立生成素材目录或 PNG 源图，现有素材以两份 NPK 保留，未生成或虚构源图。目标原有 WindowCommon / keyoption / ActionPointSystem / HUD / privilege 等 NPK 依赖不随源码交付，不要把两份新增 NPK 当成完整运行载荷。

## 映射与合并

- [resource-map.json](resources/resource-map.json)：本次按实际磁盘 XUI 和最终 overlay 重建的图像/控件引用。
- [pvf-additions.json](resources/pvf-additions.json)：从最终 HUD 抽取的节点描述；不是无条件覆盖指令。
- [npk-map.json](resources/npk-map.json)：两份新增 NPK 的内部 IMG 名称要求。
- [历史运行资源帧映射](verification/resource-map.json)：历史完整载荷检查，记录帧号和 frame_count；其中其他 NPK 未随本交付附带，说明见 [verification/README.md](verification/README.md)。

操作顺序：备份目标 → 导出目标 HUD/菜单 → 检查父容器和 ID 唯一性 → 语义合并到独立候选 → 对每个新增/修改路径回读 → 核对 IMG 名称、大小写与帧范围 → 使用匹配目标的外置 PVF CLI 做深检 → 经授权后联调。ID 冲突、同路径异内容、同名 NPK 异摘要都应停止，不应吞掉其他功能；NPK 冲突按 IMG/帧合并而不是强制覆盖整个文件。

本次只涉及 UI，不新增或修改物品登记，**无需新增 .lst 注册**。配套 C# 逻辑按 [server/README.md](server/README.md) 接入；安装器算法及其外部依赖见 [installer/README.md](installer/README.md)。本次没有修改原始 PVF、游戏目录或实际运行环境。
