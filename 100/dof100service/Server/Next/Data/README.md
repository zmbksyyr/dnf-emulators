# 配套服务端资源

本目录随本次完整仓库候选一起交付，运行服务端不需要再从旧服务端或研究电脑寻找文件。PVF是匹配客户端Script.pvf的原样副本，配套sk.dat和资源解码配置一起保留；服务端只读这些文件，不修改客户端资源。

| 文件 | 用途 |
| --- | --- |
| channel_info.etc | 频道请求使用的匹配脚本 |
| Pvf/Script.pvf | 服务端职业模板、区域等定义；与此次匹配客户端PVF逐字节相同 |
| Pvf/sk.dat | 此封装PVF的配套文件 |
| Pvf/Client100Profile.json | 此封装PVF的读取配置；不包含玩家账号数据 |
| resource-manifest.json | 四个资源的文件大小与SHA256清单 |

从仓库根运行[CHECK_RESOURCES.bat](../../../Tool/Commands/CHECK_RESOURCES.bat)可检查默认资源。一键启动.bat 和 Tool/Commands/START_SERVER.bat会先做同样的检查，再自动编译、启动。默认布局和修改路径见[Setup](../../../Docs/Setup.md)。不要只下载源码子目录而漏掉本目录。

四个资源是维护者本次指定交付的精确范围，不代表可以顺带提交客户端EXE/DLL、NPK、其他密钥、完整抓包、转储、玩家库或本机配置。读取配置内容不输出到日志。若更换PVF，必须同时确认其配套文件及兼容性，并维护清单和验证结果，不通过改哈希掩盖损坏。

资源来源和许可状态见[配套资源说明](../../../Docs/BundledResources.md)与[第三方通知](../../../THIRD_PARTY_NOTICES.md)。
