---
name: client-crash-diagnostics
description: 客户端闪退、服务端异常时收集与阅读诊断包（dump、WER、日志）。用户报告闪退、错误弹窗或服务端崩溃时使用。
---

# 客户端闪退与诊断包

1. 生成诊断包：`Tool/New-DiagnosticBundle.ps1`；需要 dump 时先用 `Tool/Configure-CrashDumps.ps1` 配置，`Tool/Read-MiniDump.ps1` 读取。
2. 阅读顺序与证据边界按 [Diagnostics](../../Docs/Diagnostics.md) 的"AI 读取顺序与证据边界"。
3. 同时查看本次的帧记录（技能 `capture-analysis`），定位闪退前最后的 S2C 包。
4. 默认只改服务端；确需客户端分析时先说明证据缺口并征得用户同意，分析记录目标文件 SHA-256、版本、基址与 VA/RVA。
5. 未观察到的客户端行为不报告为通过。
