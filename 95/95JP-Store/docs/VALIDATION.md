# 本次交付验证

时间：2026-12-03（北京时间）。平台：Windows x64；.NET SDK：10.0.404。全部命令针对独立导出副本运行，未连接正式服、读取生产数据库或启动常驻游戏服。

| 项目 | 结果 | 范围 |
| --- | --- | --- |
| 三项目 Release 构建 | 通过，退出码 0 | 0 警告、0 错误；DfoServer、PvfLib、ArchitectureCheck |
| 架构工具自测 | 通过，退出码 0 | `PASS 21 architecture assertions` |
| `--help` | 通过，退出码 0 | 帮助入口可用，无需 PVF |
| `--selftest-tcp-list-json` | 通过，退出码 0 | 注册表可导出；没有执行 TCP 测试 |
| 导出副本 `--selftest-core` | 失败，退出码 1 | 在普雷创建者位置断言停止 |
| 原部署版 DLL `--selftest-core` 对照 | 同样失败，退出码 1 | 同一断言、同一调用位置 |
| 真实 PVF、资源 TCP 与实机 Boss 流程 | 本次未执行 | 不扩展来源版本的历史验收结论 |

核心测试首个错误：

```text
Server failed: System.InvalidOperationException: FAIL: 普通普雷创建者默认第1队第1格，仍保留原加入顺序Slot0
at DfoServer.PreyTeamProtocolTests.RunCore() ... PreyTeamProtocolTests.cs:117
at DfoServer.SelfTestRunner.RunCoreAsync(...) ... SelfTestRunner.cs:26
```

上述失败前，日志输出了引导终局回候战、攻坚通关公告、漩涡常驻遭遇、失落之地门禁、眩惑边界、发行默认、导入保护及普雷资源／战场等已执行项目的通过信息。自测在首错停止，不能据此宣称完整核心测试通过。此次还未执行到需要实际 PVF 的不渝之咏检查；其他环境执行到该处且缺 PVF 时可能输出 `SKIP`。

源码整理验证：逐文件对比来源快照，唯一变化的 C# 文件为脱敏后的 `LegacyCapsuleIntegrationTests.cs`；另外三个变更文件是两个启动脚本提示和 PvfLib 文档。所有其他原始源码与构建资源保留原 SHA256。新增说明、Git 规则与解决方案分别列在 `EXPORT_MANIFEST.json` 中。

最终 ZIP 使用显式文件筛选生成，不受是否执行过构建影响；生成后逐项验证归档内容与清单 SHA256，并拒绝数据库、PVF、私钥、证书、编译产物、bin / obj 或日志目录进入包。

`docs/validation/` 中保留简化路径后的构建及测试记录。与来源目录逐文件比对、源文件总数和完整校验值见 `EXPORT_MANIFEST.json`。ZIP 的完整 SHA256 随包另行提供。
