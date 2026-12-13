---
name: capture-analysis
description: 用服务端帧记录（frames.jsonl / packets.log）定位"点击后无变化"、断线、拒绝等协议问题。用户贴出抓包、说某操作没反应或掉线时使用。
---

# 抓包定位

## 日志位置

```text
Server/runtime/logs/frames.jsonl                 完整结构化帧：RawHex / BodyHex / PlainBodyHex、方向、class/opcode、seq、Outcome、Detail
Server/runtime/logs/captures/<id>/packets.log    本次会话可读文本
Server/runtime/local-server.stdout.log / .stderr.log
Server/runtime/local-run.json                    本次 Capture.Id 与日志路径
```

## 步骤

1. 从 `local-run.json` 找到本次 Capture.Id，按时间定位问题操作前后的 `Received`（C2S）/`Sent`（S2C）。
2. 看请求帧的 `Outcome`：`UnsupportedOpcode`（无处理）、`PENDING`（无回复）、`Rejected*`（我方状态机拒绝）、异常。
3. `Rejected*` 先查对应模块的状态机与 owner（见 `Docs/Modules/<模块>.md`），这通常是我方问题而不是缺包。
4. 无处理/无回复的 op 才需要对照成品服抓包。
5. 结论写明：方向、class/opcode、字段与长度依据、对应客户端消费者；不发通用成功包凑通过。

参考：[Capture](../../Docs/Capture.md)、[Protocol](../../Docs/Protocol.md)、[Diagnostics](../../Docs/Diagnostics.md)。
