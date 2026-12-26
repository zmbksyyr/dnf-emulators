# 阿拉德服务端管理器

从服务端根目录双击「启动服务端管理器.cmd」，或运行 WindowsApp 下的服务端管理器.exe。依赖 .NET 10 Windows 桌面运行时。安装 .NET 10 SDK 后可以用根目录的一键编译服务端管理.bat 重新编译。Desktop 目录包含 WPF 源码。

本机管理器按所在服务端目录定位 config.json、server-ip.txt、state 和 log。角色、邮件与活动走本机 GM 管道。物品及任务名称取自 GmWeb/bin/Release/net10.0 的 items.json 和 quests.json。

在概览页启动、停止或重启服务端。关闭管理器不停止服务器。

拍卖写入、全服次数调整仅在停服后执行，写入前备份原文件。切换成长活动前还应关闭游戏。停止和重启会结束服务进程，请确认角色已退出。

## GM 与拍卖行物品图标

GM 邮件发物品和拍卖行共用一份图标缓存。

搜索名称后按回车可展开带图标的列表。选中结果或填写物品 ID 后，下方会显示大图标、名称、类别和编号。确认上架前可再次核对图标和总价。查询挂单会显示物品图标，保留原有的物品 ID、编号、数量、单价和卖家信息。

管理器直接读取 WindowsApp/item-icons.bin。把管理器放到另一台机器时，请带上这个文件和 GmWeb/bin/Release/net10.0/items.json。看图标不需要在服务器安装客户端或编辑器。缓存缺失时仍可用文字和 ID 搜索。没有图标的物品会显示问号。

客户端资料更新后，先更新 GM 物品索引，再在有客户端的电脑运行 ServerManager/更新拍卖行图标.cmd，完成后重开管理器。生成需要 .NET 10 SDK、已编译的 FreshRoot.dll、本机 Script.pvf、同目录下的 ImagePacks2 和 AradForge。默认使用物品索引记录的 PVF 路径及服务端上一级的 arad-forge-windows-x64/arad-forge.exe。也可依次传入 PVF 和编辑器的完整路径。

生成工具通过本机 AradForge 的独立只读会话获取对应帧。它不会保存 PVF 或修改 NPK。没有明确对应关系的宠物或缺失帧不会使用相邻图片。只有生成并校验完成后才替换旧缓存。
