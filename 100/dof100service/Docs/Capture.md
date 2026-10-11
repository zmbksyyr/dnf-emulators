# 抓包与故障定位

当前[JsonLinesDiagnosticSink](../Server/Next/src/Serve100.Infrastructure/Diagnostics/JsonLinesDiagnosticSink.cs)保存完整应用帧RawHex、方向、class/opcode、连接、长度、Outcome和Detail。本轮只增加读取/启动脚本，不改现有记录逻辑、不增加日志轮换或新协议参数。

## 一键应用帧记录

1. 按[开始使用](../开始使用.md)运行“一键启动.bat”，服务端会记录完整应用帧。
2. 等FoundationReady后启动客户端，记录操作时间、技能/角色/目标数值等，重现成功或失败。
3. 另开终端运行CAPTURE.bat选2，或CAPTURE.bat -Mode Snapshot。结果位于Server/Next/runtime/diagnostics/capture-时间-随机号。
4. 根据manifest核对完整记录数与SHA；RawHex保持原字节，文本换行规范为LF。建议正常停服后保存快照，避免运行中未完整尾行。

快照遇到损坏完整JSON明确失败；未完整尾行会在收据中登记舍弃。当前日志持续追加，没有自动轮换，长期运行需正常停服后自行归档；脚本不会删现有日志。

记录数不等于唯一网络包数，同一个帧可能有收到、处理或发送诊断。Sent只表示本机Socket发送完成，不证明客户端界面更新。分析时沿[RepairGuide](RepairGuide.md)追消费者，区分线上帧、包体和启动器分发视图。

## 可选网络抓包

CAPTURE_NETWORK.bat调用自行安装的Wireshark/TShark与Windows抓取驱动。显示接口列表后选择实际接口，本机游戏使用loopback。默认过滤有效配置中的频道/游戏TCP端口，60秒停止；也可：

```powershell
.\Tool\Commands\CAPTURE_NETWORK.bat -Interface 1 -Seconds 30
```

接口1仅示例，必须按本机列表选择。输出私有network.pcapng；不存在工具或接口不可用时明确失败，不自动安装驱动。参数依据[TShark官方说明](https://www.wireshark.org/docs/man-pages/tshark.html)。

应用帧日志不含IP/TCP头、重传和网络分段；pcapng用于传输层分析，两者互补。完整原始材料可能有账户/位置等私有数据；公开Issue只给必要错误、步骤及经过审查的最小复现，勿直接上传整份日志/抓包、profile或玩家库。
