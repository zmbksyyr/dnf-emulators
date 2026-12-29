# 更新记录（CHANGELOG）

只记每个节点的结论；详细规格、根因与证据见 `docs/` 下对应报告。

## 2026-12-26 · 首次开源整理
- 整理出可公开的 `server/`（Go 服务端快照）、`launcher/`（登录器 v3 源码）、`docs/`（规格/报告/清单/摘录）、`client-patch/`、`tools/`。
- 去除本机绝对路径、账号、存档、日志、编译产物；登录器脚本改为可移植参数；给出一份脱敏的 `launcher/configs/launcher.json.example`。
- 加 README / LICENSE（AGPL-3.0）/ CONTRIBUTING / .gitignore。

### 此前（维护者本地，hotfix 迭代）
- hotfix-a（12-25）：太初装备穿戴（PVF 装备模板回退）、普通频道切换、结束游戏按钮 16B 应答。
- hotfix-b：结束游戏完整流程（2286 汇总 → 确认 → 断开，exit_code 0）。
- hotfix-c：op143 教程 flag 回 ack；完成标志并入存档 flags。
- hotfix-d：选角快照补齐 StoryDigest / UiGuide / Synopsis，修复进游戏重播剧情。
- hotfix-e（阶段 6）：op80 2B 付费强化/增幅（金币 + 3037/3242）、2C 升级药水（44 号使用 → 257 通知 → 掷骰加成）。
- hotfix-f（6b）：修付费材料只扣 1、实现无保护碎装（488 提示）、成功刷新不再重发全量背包。
- hotfix-g（6c）：碎装奖励补无色小晶块并按材料页落位（3037×27 + 3243/3244）；保护字段按蓝本不动。
- 阶段 6d：客户端 `dstr.dat` 字符串 35068 → 「保护券已被消耗」。
- hotfix-h（阶段 7）：op2135 装备升级初版（请求/回包、两表解析、原子提交、重放）。实机升级成功且重登保留，但材料扣取与升级逻辑不对。
- hotfix-i（阶段 7b）：op2135 纠偏——费用数值复核无误；Mode2 武器跳过选项等级/经验门槛，仅领域之主防具校验四属性等级≥80；领域之主成功清空 `state[154:175]` 并删 `item_random_options`（`ClearRandomOptions`，同事务/幂等）。单测通过；可正常起服进游戏，但**未做 op2135 点击实测**（events 无 2135 请求）。未闭合：账号共享材料、40 次限额/command2640。
