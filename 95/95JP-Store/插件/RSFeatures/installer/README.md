# 安装器源码与历史载荷契约

本目录供研发复核安装/检查/回滚算法，**不提供安装器、游戏、宿主、插件或 PVF CLI 二进制，也不是可直接安装包**。Installer.cs 保持原有 .NET 2.0 业务逻辑；当前整理仅调整构建输出和参考脚本路径。

## 文件与构建

- [Installer.cs](Installer.cs)：校验模块/载荷、PVF 语义合并、深检、备份、逐文件原子切换和回滚。
- [build-installer.cmd](build-installer.cmd)：使用系统 .NET Framework v2.0.50727/csc.exe，编译 x86 程序至根目录 ignored `build/installer/RSFeaturesSetup.exe`。需要相应框架编译器（通常由 .NET 3.5 可选功能提供），不自动安装依赖。
- [Check.cmd](Check.cmd)、[Install.cmd](Install.cmd)、[Rollback.cmd](Rollback.cmd)：研发参考启动入口，调用上述构建输出；会先拒绝缺少完整独立载荷的目录。**不要向它们传入真实客户端来替代隔离测试。**
- [legacy-hudbar.xui](legacy-hudbar.xui)：已知旧 HUD 条的比对基准。
- [payload.sha256](payload.sha256)：本次保留的磁盘 XUI、两份新增 NPK 和 PVF overlay 数据清单；[package.sha256](package.sha256)：本次安装器源码/脚本/基准数据及 payload 清单的摘要。两者均以 **RSFeatures 根目录**为相对路径基准，在所有调整结束后重算；它们是研发文件清单，**不是 Installer.cs 所需的完整运行包清单，不能直接复制到构建输出目录使用**。全体交付文件身份以 [MANIFEST.sha256](../MANIFEST.sha256) 为准；旧完整载荷摘要只在有解释的历史证据中保留。

## 另行组装运行参考所需条件

Installer 的 root 是生成 EXE 所在目录，不是本源码目录。若以后明确授权组装独立测试包，维护者须在该目录外置：`tools/pvf.exe`、`tools/legacy-hudbar.xui`、`pvf-overlay/ui/hud/*.xui`、`client/` 下完整运行载荷，以及为该组合重新计算的 payload.sha256 / package.sha256；不要将本次研发 ZIP 的 MANIFEST 当作安装载荷清单。资源可从 [resources/](../resources/) 取授权子集，但两份新增 NPK 和四份 XUI 不是完整运行载荷。宿主和内核授权仍须核实。

外置 PVF CLI 必须兼容原调用契约：cat、put/add（--stdin --out，add --type unicode）、verify --deep，以及原错误/深检输出判断。未附 CLI 源码或二进制，本次未重新验证 CLI。Installer 的 Baseline 当前要求 Win10/11 x64，且必须匹配 ARAD/95JP 摘要；.NET 2.0 兼容不代表支持旧系统的 PVF 内核。

算法只向 HUD 补 ID65001—65003，菜单保留并查重，同名 NPK 异内容拒绝覆盖；候选回读和深检通过后才切换，失败尝试回滚。不要把文件级回滚等同于整个过程单一事务。历史安装/幂等/冲突证据见 [verification/README.md](../verification/README.md)，并非本次运行结果。
