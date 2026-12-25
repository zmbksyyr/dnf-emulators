# 阿拉德服务端管理器

从服务端根目录双击「启动服务端管理器.cmd」，或运行 WindowsApp 下的服务端管理器.exe。依赖 .NET 10 Windows 桌面运行时。安装 .NET 10 SDK 后可以用根目录的一键编译服务端管理.bat 重新编译。Desktop 目录包含 WPF 源码。

本机管理器按所在服务端目录定位 config.json、server-ip.txt、state 和 log。角色、邮件与活动走本机 GM 管道。物品及任务名称取自 GmWeb/bin/Release/net10.0 的 items.json 和 quests.json。

在概览页启动、停止或重启服务端。关闭管理器不停止服务器。

拍卖写入、全服次数调整仅在停服后执行，写入前备份原文件。切换成长活动前还应关闭游戏。停止和重启会结束服务进程，请确认角色已退出。
