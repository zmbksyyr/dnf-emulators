# 抓包与故障定位

当前[JsonLinesDiagnosticSink](../Server/src/Serve100.Infrastructure/Diagnostics/JsonLinesDiagnosticSink.cs)保存完整应用帧RawHex、线上包体BodyHex、可解码的明文包体PlainBodyHex，以及方向、class/opcode、sequence、连接、长度、Outcome、Detail和解码/解析错误。字段不截断；沿用既有协议、压缩和频道保护解码器，无法解码的记录保留原始帧并标记Unavailable或Invalid。

## 写入、排空与故障

帧记录使用单个写入owner及有界轮换文件，默认队列容量64条，容量参数允许1至4096。队列满时等待或响应调用方取消，不丢弃新记录；入队前复制Raw、Body和PlainBody，避免调用方后续修改字节。容量限制条数，实际保留内存仍取决于各条完整记录的大小。完整记录不截断；超出单池额度的记录明确失败。

自动运行日志总额度为100 MiB，按来源分池并跨启动会话累计：帧32 MiB、结构化事件16 MiB、窗口文本24 MiB、服务端stdout/stderr各8 MiB、窗口错误2 MiB、辅助元数据9 MiB、启动器1 MiB。轮换归档使用稳定的时间与随机代名，单来源最多保留当前文件和一代归档；同池旧会话及更旧归档按额度淘汰。新记录保留完整原帧，但额度之外的旧历史不再保证可恢复。显式Snapshot、pcap及dump是用户主动导出的证据，不计入自动运行日志100 MiB，不自动裁剪这些导出证据。

第一条未刷新的记录启动默认1秒刷新窗口；持续写入时也检查窗口，空闲且没有未刷新记录时不保留定时任务。大记录填满缓冲可能更早写出，实际可见时间还受序列化、调度和磁盘延迟影响。`RecordAsync`成功表示已入队，不表示已写入磁盘；正常关闭先停止连接生产记录，再完成队列、排空已接受记录并刷新尾部，等待写任务结束。

打开、写入、刷新和关闭失败保留首次异常，并通过`Completion`、后续写入及`DisposeAsync`传播；失败会释放等待入队的调用，不把日志失败记作成功。本项目当前帧sink属于必须报告失败的诊断，未接入“磁盘错误后自动禁用抓包并继续游戏”的可选sink。实时窗口、网络抓包等可选观察工具的错误分别记入各自状态和错误输出，不能据窗口关闭推断服务端帧记录停写。以后接入可选记录器时，须明确禁用状态、一次错误报告及游戏继续策略，不能直接吞掉当前sink异常。

普通Flush及正常关闭排空不等于断电持久性；强制终止可能损失队列、进程缓冲或系统缓存中的数据。角色资产的关键审计需和业务写入在同一SQL事务提交，按[资产约束](AssetRules.md)、[存储](Modules/Storage.md)及[离线维护](OfflineMaintenance.md)执行，不能用frames.jsonl或控制台成功行代替提交事实。Host保留JsonConsole并在每个RunId的独立目录保存结构化事件，帧、分派、入队和发送共享请求关联信息；日志writer失败会触发停服并保留原异常，清理时的二次异常另存。客户端退出监视及AI分析包见[诊断说明](Diagnostics.md)。

## 自动实时窗口与日志

启动前的历史日志维护在核对并关闭本项目服务端后进行。服务端归属识别接受 Windows 路径中的反斜杠、正斜杠和混合分隔符，仍要求完整 Host、根目录、可执行文件及进程身份匹配，避免漏停直接启动的同目录服务端后与帧记录锁冲突。日志锁由实际写入进程持有；不通过删除锁文件或忽略占用错误绕过单写入者约束。

“一键启动.bat”和“编译并启动.bat”默认在服务端就绪后、客户端启动前打开实时抓包窗口。重复启动先关闭本项目旧窗口；“一键关闭.bat”等待最后日志写完并关闭窗口。`-NonInteractive`隐藏显示窗口，仍写日志；`-NoCapture`只禁用显示窗口，服务端完整帧记录继续。

诊断监视器通过已绑定的进程句柄确认服务端在 `stop.request` 后实际以退出码 0 结束时，在 `exit-<IncidentId>.json` 保存运行标识、完整进程身份、关闭请求时间和实际退出时间。该退出记录标为 `Collection.State=MetadataOnly`，无需等待迟到的崩溃材料或生成诊断包。只有监视器确认本次仅有这一例正常服务端退出，且没有待处理的客户端身份、观察缺口或待完成证据时，才提前结束排空。客户端、启动器、未计划或非零退出沿用原采集窗口，身份未核实的回执继续等待核对并保留缺口。

每次启动的收据`Server/runtime/local-run.json`记录本次Capture.Id、窗口进程身份和日志路径：

```text
Server/runtime/logs/frames.jsonl                     当前一代完整结构化帧记录
Server/runtime/logs/frames.jsonl.<代名>.retained      有限保留的上一代帧记录
Server/runtime/logs/captures/<id>/session.json        本次来源、服务端身份和开始偏移
Server/runtime/logs/captures/<id>/packets.log         窗口的完整可读文本，含原始包和明文
Server/runtime/logs/captures/<id>/viewer.log          窗口启动及读取/解析错误
Server/runtime/logs/captures/<id>/status.json         状态、记录数、错误数和读取偏移
Server/runtime/local-server.stdout.log               服务端标准输出
Server/runtime/local-server.stderr.log               服务端启动或运行错误
```

窗口按P暂停/恢复显示、按Q关闭显示。暂停显示时`packets.log`仍持续写入；关闭窗口后`frames.jsonl`继续记录。窗口长行显示最多1024字符，当前保留的磁盘记录保留完整内容。新会话的开始偏移绑定源文件身份；轮换后先读完旧代完整行，再从新代零偏移读取，同长度新文件也不会沿用旧偏移。跨代未完整尾行登记并舍弃，不与新代拼接；准备时的源代已经淘汰会明确提示保留范围缩小。

窗口与`packets.log`只对实际`Received`（C2S）和`Sent`（S2C）展开完整字节，不再重复展开`SendEnqueued`、`Sending`及正常分派阶段。同一真实网络帧对应一次收或发显示；拒绝、发送失败、解析错误等另显示简短诊断，不重印原帧。完整服务端JSON仍可保留各处理阶段。`status.json`分别记录读取记录数、显示数、抑制数、错误数、源身份与代内偏移。

窗口和`packets.log`按字节空格显示十六进制：`plain:`是解码后的二进制包体，`raw:`是完整线上帧，`body:`在解码改变包体时显示线上包体。标题行显示明文长度、`plain=OK/UNAVAILABLE/DECODE_FAILED`与`codec=plaintext/zlib/zlib+AES-128-ECB`。未压缩游戏包的线上包体本身就是明文，因此`BodyHex`与`PlainBodyHex`相同是正常情况。无法解码时不把原始字节标作明文。

已确认的频道S2C10脚本另有严格UTF-8的`text:`视图，只在该视图中消费最多15字节的AES零填充；完整`PlainBodyHex`保持原样。UTF-8或填充异常显示`text-error`，二进制明文和原始帧继续保留。其他二进制协议包不猜测字符编码或字段含义。

AI分析优先读`frames.jsonl`和对应`session.json`，再结合`packets.log`、`viewer.log`及服务端错误日志。PlainBodyEncoding说明wire、zlib或channel-zlib-aes来源；DecodeStatus/DecodeError描述帧与解码结果，ParseError描述处理器字段解析失败。明文是二进制十六进制，不自动解释未知字段；频道解密结果保留原协议填充字节，日志不写解密密钥。

## 一键应用帧记录

1. 按[开始使用](../开始使用.md)运行“一键启动.bat”，实时抓包窗口就绪后启动客户端，服务端记录完整应用帧。
2. 等FoundationReady后启动客户端，记录操作时间、技能/角色/目标数值等，重现成功或失败。
3. 另开终端运行CAPTURE.bat选2，或CAPTURE.bat -Mode Snapshot。结果位于Server/runtime/diagnostics/capture-时间-随机号。
4. 根据manifest核对完整记录数与SHA；RawHex保持原字节，文本换行规范为LF。建议正常停服后保存快照，避免运行中未完整尾行。

快照先打开当前保留文件的共享读句柄并记录各自长度，再截取这些字节边界以内的完整行；后续并发rename或删除不改变已打开句柄所属的原代。枚举后、打开前已经淘汰的文件登记在`SkippedDuringOpen`；快照不是全历史或某一时刻的事务快照。损坏完整JSON或UTF-8明确失败；任何无换行尾行（即使其JSON已合法）都登记舍弃。运行中快照不包含尚在队列或缓冲中的完整记录，也不追入固定字节边界之后的追加。收据保留源身份、实际截取长度、尾行字节、记录数和SHA256，RawHex保持原始完整字节。

诊断分析包同样只收集当前保留代的固定字节范围，逐项保存来源文件身份。启动会话起点只应用到身份匹配的源代，后续代从零开始；起点源已被淘汰，或旧收据只有非零偏移而没有文件身份时，从当前保留范围零偏移收集并明确登记`RetentionGap`，不宣称本次会话完整历史。诊断包继续保留未完整原始尾字节并标记，便于排错；与应用帧Snapshot舍弃尾行的合同分开。

记录数不等于唯一网络包数，同一个帧可能有收到、处理或发送诊断。Sent只表示本机Socket发送完成，不证明客户端界面更新。分析时沿[RepairGuide](RepairGuide.md)追消费者，区分线上帧、包体和启动器分发视图。

## 可选网络抓包

CAPTURE_NETWORK.bat调用自行安装的Wireshark/TShark与Windows抓取驱动。显示接口列表后选择实际接口，本机游戏使用loopback。默认过滤有效配置中的频道/游戏TCP端口，60秒停止；也可：

```powershell
.\Tool\Commands\CAPTURE_NETWORK.bat -Interface 1 -Seconds 30
```

接口1仅示例，必须按本机列表选择。输出私有network.pcapng；不存在工具或接口不可用时明确失败，不自动安装驱动。参数依据[TShark官方说明](https://www.wireshark.org/docs/man-pages/tshark.html)。

应用帧日志不含IP/TCP头、重传和网络分段；pcapng用于传输层分析，两者互补。完整原始材料可能有账户/位置等私有数据；公开Issue只给必要错误、步骤及经过审查的最小复现，勿直接上传整份日志/抓包、profile或玩家库。
