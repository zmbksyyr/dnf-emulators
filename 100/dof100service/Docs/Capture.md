# 抓包与故障定位

当前[JsonLinesDiagnosticSink](../Server/Next/src/Serve100.Infrastructure/Diagnostics/JsonLinesDiagnosticSink.cs)保存完整应用帧RawHex、线上包体BodyHex、可解码的明文包体PlainBodyHex，以及方向、class/opcode、sequence、连接、长度、Outcome、Detail和解码/解析错误。字段不截断；沿用既有协议、压缩和频道保护解码器，无法解码的记录保留原始帧并标记Unavailable或Invalid。

## 自动实时窗口与日志

“一键启动.bat”和“编译并启动.bat”默认在服务端就绪后、客户端启动前打开实时抓包窗口。重复启动先关闭本项目旧窗口；“一键关闭.bat”等待最后日志写完并关闭窗口。`-NonInteractive`隐藏显示窗口，仍写日志；`-NoCapture`只禁用显示窗口，服务端完整帧记录继续。

每次启动的收据`Server/Next/runtime/local-run.json`记录本次Capture.Id、窗口进程身份和日志路径：

```text
Server/Next/runtime/logs/frames.jsonl                     持续追加的完整结构化帧记录
Server/Next/runtime/logs/captures/<id>/session.json        本次来源、服务端身份和开始偏移
Server/Next/runtime/logs/captures/<id>/packets.log         窗口的完整可读文本，含原始包和明文
Server/Next/runtime/logs/captures/<id>/viewer.log          窗口启动及读取/解析错误
Server/Next/runtime/logs/captures/<id>/status.json         状态、记录数、错误数和读取偏移
Server/Next/runtime/local-server.stdout.log               服务端标准输出
Server/Next/runtime/local-server.stderr.log               服务端启动或运行错误
```

窗口按P暂停/恢复显示、按Q关闭显示。暂停显示时`packets.log`仍持续写入；关闭窗口后`frames.jsonl`继续记录。窗口长行显示最多1024字符，磁盘中保留完整内容。新会话从启动前记录的日志偏移开始，既有日志不清空；服务端标准输出及错误日志也持续追加，每次启动写入时间分隔行。

AI分析优先读`frames.jsonl`和对应`session.json`，再结合`packets.log`、`viewer.log`及服务端错误日志。PlainBodyEncoding说明wire、zlib或channel-zlib-aes来源；DecodeStatus/DecodeError描述帧与解码结果，ParseError描述处理器字段解析失败。明文是二进制十六进制，不自动解释未知字段；频道解密结果保留原协议填充字节，日志不写解密密钥。

## 一键应用帧记录

1. 按[开始使用](../开始使用.md)运行“一键启动.bat”，实时抓包窗口就绪后启动客户端，服务端记录完整应用帧。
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
