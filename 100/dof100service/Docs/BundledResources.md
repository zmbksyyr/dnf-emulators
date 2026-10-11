# 配套资源与下载完整性

本次维护者明确要求将服务端必需资源与源码一起交付。完整Repository包括Server/Next/Data/channel_info.etc，以及Data/Pvf下的Script.pvf、sk.dat、Client100Profile.json。普通启动不再要求取得旧服务器目录、脱壳研究材料或原始抓包。

Script.pvf直接复制自本次匹配客户端，未解密重打包或改写；其SHA256为C54B5AE9845E068D6AB9F5EC03CF2B6D5984DABC3539ACF9231384CEF8DB8348，大小300635816字节。sk.dat同样取自配套客户端。频道文件及封装读取配置取自已验证可运行的服务端配套资料，四者均保留原始字节。

精确文件清单见[resource-manifest.json](../Server/Next/Data/resource-manifest.json)。[CHECK_RESOURCES.bat](../Tool/Commands/CHECK_RESOURCES.bat)只输出文件名、大小和核对结果，不显示解码配置内容。高级 Tool/Commands/START_SERVER启动前自动检查；缺失或损坏时指出具体路径并返回非零退出码，不等到编译后才显示异常堆栈。

默认配置相对Server/Next解析，服务端不读取本机DNF.exe。local.json和环境变量仍可指定其他只读资源路径；检查工具对自定义路径检查文件存在性，最终封装解析和业务资源验证由Host执行。替换资源不代表已经完成相应客户端的兼容/UI验收。

## 仓库与交付范围

将交付包Repository目录内的全部文件导入仓库，包含.gitignore及Server/Next/Data。四个资源已作精确忽略规则例外，普通git add .会包含它们，不需要git add -f。没有使用Git LFS或外部下载链接，ZIP与普通Git检出得到相同资源字节。仓库因此增加约300 MB数据；原包 Checks 和 file-manifest.json 属于历史交付材料，不参与运行，不能代替 Repository/Data。

客户端EXE/DLL、启动器二进制、NPK、玩家数据、原始抓包、dump及个人配置没有进入这个包。使用配套客户端是独立事项；只启动服务端无需安装客户端。

## 来源与许可记录

此资源交付范围根据维护者本次明确要求整理。资源的权利和授权范围不由服务端代码的许可证推导，也不由打包行为改变；此候选没有附加或声称第三方游戏资源的新许可证。顶层源码许可仍为PENDING，见[LICENSE_STATUS](../LICENSE_STATUS.md)。保留[第三方来源通知](../THIRD_PARTY_NOTICES.md)，发布时由维护者落实源码与资源各自的授权范围。
