# 2026-12-03 频道、强者之路与安徒恩：可移植重建工具

本目录是客户端显示修复配套源码，不属于服务端运行模块。Python 3.10或更新版本；仅用标准库，无需安装依赖。

## 文件

- [EXE应用器](apply_client_delta.py)与[最终EXE差异](client-final-byte-delta.json)：从完整输入哈希固定的原版重建最终整合版，24段差异及4096字节新增节。包含普通标题、安徒恩入口/路由、RuntimeLayout兼容变化。
- [NPK应用器](apply_exact_npk_delta.py)与[NPK差异](original-to-v4.exact-delta.json)：从固定原版重建强者之路frame41图片及V4校验修复；其余图片与帧保留。

这些是2026-12-04根据哈希命中的现存产物提取的字节级重建器，**不是遗失的原汇编emit源码或原图片制作脚本**。原始输入不在本包。输入版本不同就停止，不尝试“兼容”未知版本。

## 默认只在内存校验

在本目录执行，路径换成人工选定的离线原版副本；不要把示例理解成安装命令：

```powershell
python apply_client_delta.py --original "<离线原版EXE路径>"
python apply_exact_npk_delta.py --original "<离线原版NPK路径>" --delta original-to-v4.exact-delta.json
```

两个命令默认均不写产物、不启动游戏、不联网、不改配置。可选`--output`用于显式创建新文件；拒绝覆盖既有文件和输入。NPK输出扩展名须为`.NPK`。只指定离线分析输出路径，不要指定到安装中的客户端。

## 版本身份

| 对象 | 字节数 | SHA256 |
| --- | ---: | --- |
| EXE输入 | 107012096 | `f0c0bae025f3d07b2bd34b9d131b35a5be756dfc096ee5da0beff6199d5847de` |
| EXE最终输出 | 107016192 | `26c0e1db8a0f9be569c116ad4bec6419b075126c9dc68df0bd17dd5185af037f` |
| NPK输入 | 2054759 | `3427e0b004bb398511c584560ae7ccb6ab351aac4ece5be1532fae1138103d97` |
| NPK最终V4输出 | 2068196 | `8add0e91a9c9e853cae484d9329e770aa6950304a47b98aede40462d93637a8f` |

匹配的95JP.dll为1845248字节、SHA256 `8186fa30479b45e9bdd7d9ff7d56d7b63ffcde9655c1ec521f6004c9ab5d590d`；此次修复未修改该DLL。RuntimeLayout变更位于EXE内部，不是DLL补丁。

目标资源basename：`sprite_interface2_channel_channelselect_channelslot.NPK`；实际IMG为`sprite/interface2/channel/channelselect/channelslot/channelslot4.img`的frame41。V4的raw1340..1371写入`sha256(data[:1326])`。delta数据中的局部哈希、完整输出哈希与校验区都必须通过。

完整字节一致不是完整安全认证，也不是客户端UI验收。仅在有权修改的匹配版本离线副本上使用；先备份，再在隔离环境人工测试。不要用Anton历史冻结候选代替最终整合版。
