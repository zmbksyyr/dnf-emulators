// =====================================================================================
// 编年史（Chronology）—— 清除记录，不是实现。
//
// 结论（2026-10-27 取证）：本构建（客户端 DNF.exe 56.2.17）**没有编年史代码**，面板不可达
// ⇒ 无 C2S 号、无 S2C 消费方 ⇒ 服务端不注册、不实现、不落库。
// 完整证据与数据模型见 work\evidence\chronology.md；原始实现备份见
// work\evidence\chronology\legacy_Cn115Chronology.cs.bak。
//
// 为什么清掉原实现：原文件建立在两条与事实相反的断言上。
//   1) "PVF 里没有年史数据表" —— 错。Script.pvf 有 3 张真表（已导出到
//      work\evidence\chronology_dump\）：
//        n_quest/chronology/chronology.cos         169 474 B  客户端展示：赛季/组/文章/外链
//        n_quest/chronology/chronologicaltable.cos  17 354 B  组解锁表：[index] N + [open quest] <任务号>
//        n_quest/chronology/dnfsynopsis.cos          1 834 B  篇章解锁表：[index] N + [quest index] <任务号>
//      另外还有 9 个 ui/dnfchronology/*.xui 面板定义与 string/chronology.chn.str（1 191 条文案）。
//   2) "条目 = 已完成剧情任务（PvfQuestChain.IsStory）" —— 臆测。真模型是
//      「组 / 文章由 [open quest] / [quest] 指定的那个任务解锁」，不是"所有剧情任务各算一条"。
//
// 反证依据（可用 work\chronprobe、work\chronscan 复算）：
//   * 客户端 exe 全盘 ASCII + UTF-16LE 搜 "chronolog" → 0 命中；"DNFChronology"、
//     "chronology.chn.str" → 0 命中。对照：CompoundAvatarWindow 在两份 exe 副本的命中偏移
//     完全一致（253 599 923），证明字符串不是被壳屏蔽。
//   * 6865 条 MSVC RTTI 全盘 0 命中 Chronology / Synopsis（work\tools\evid2\rtti_names.json）。
//   * 客户端目录 82 个 .dll 全部 0 命中；apollo_reslist.flist 0 命中。
//   * PVF 11 893 个 .xui 中，除 ui/dnfchronology/* 自身外无人引用 UI/DNFChronology/main.xui
//     （其余命中只是复用 DNFChronology.img 的箭头按钮）⇒ 连数据级入口都没有。
//
// 重开条件（缺一不可，见 work\evidence\chronology.md §6）：
//   ① 一个**带编年史面板**的客户端（exe 里能搜到 UI/DNFChronology/main.xui）；
//   ② 该面板的 C2S 请求号，或"服务端在角色选择/登录时主动推"的 S2C 号与载荷布局。
// 在拿到之前写任何 Build/Send 都是猜。
// =====================================================================================
