# 本地 GM 聊天桥接

`LocalGMText/v1` 是明确的本地扩展：C2S class1/opcode176，包体为U32LE ASCII字节数及1..256个可打印ASCII字节，无NUL或尾字段。服务器只识别 [四种命令](../Modules/Gm.md)。头、CRC和本地明文封装继续由现有 `PacketCodec` 与客户端协议兼容层处理。

本版去保护研究映像SHA256为 `AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`；实际匹配客户端SHA256为 `C1B772ACB7C4C5086A4AD64DA619DEA3547B73BFD2D06DB93A24367186DD0E8B`。原始枚举表确认DEBUG62、GM107和GMDEBUG176；这不证明所有原版176包体都是本扩展文本。

聊天入口RVA040455A0的19字节无RIP相对序言由版本签名保护。桥接仅转发四种命令，通过原生04FB0260/04FB0330/04FB26C0/04FB25B0/04FB1C00发包；未知、非ASCII或过长文本执行原入口。安装验证入口、API、代码摘要、写入及回滚；回滚未能复验时不恢复执行，由启动器的已归属进程退出清理回收。启动桥接由server生成的 `client.localGmCommands` 显式开启，真正账号授权在服务端命令owner中。

不构造未知GM ACK；成功由既有库存、任务及死亡通知投影。NOTI38原生reader033E8E00按actor键定位type0211对象，033EB634..033EB653在HP>0时调用HpSetter(actor,0,null,1)。掉落数0仅跳过掉落循环，仍可触发该段。独立原字节模拟已核对HP>0/0/负值，客户端实际动画与移除仍待游戏验收。

GM死亡沿既有持久死亡收据，以 `GameMaster/AuthorizedLocalGmKill/v1` 记录来源；不将服务器合成事件伪装为原生客户端报告。后续匹配玩家的原生39对已提交GM死亡仅重放，不追加经验或掉落；普通客户端死亡继续严格匹配完整原始输入。

原始分析与失败证据保存在仓库外 `rea-runtime/analysis/gm-commands-20261014`。本次复用了同哈希REA环境记录；其Node/JDK检查失败，未获得新的REA/Ghidra反编译结果。结论来自原始字节、Capstone切片、哈希核对和机器码模拟，不能声称动态游戏验收已通过。
