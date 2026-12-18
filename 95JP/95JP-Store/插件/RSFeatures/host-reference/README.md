# 宿主与 AutoFire 源码参考（2026-12-06）

**本目录是历史参考与本地修改快照，不是当前 95JP.dll / AutoFire.dll 已验证可复现的完整源码。不要将参考工程产物直接覆盖实际客户端。**

研发导航见 [README](../README.md)，真实模块守卫和端到端链路见 [DEVELOPMENT](../DEVELOPMENT.md)。下列二进制路径、摘要和核查结论属于历史来源证据，相关二进制不在本次源码交付内；本次未重新运行宿主或游戏。

## 范围与来源

来自本地 S4A21ClientPatch 源树：GameGaurd、Extensions/AutoFire、Extensions/GameNative，以及根目录 Directory.Build.props / targets；保留工程所需 cpp、h、vcxproj 和历史 ini，共 28 文件。GameNativeApi.h、PluginLoader.h 等接口随原目录保留。未收录其他插件实现、编译产物、调试数据库、个人工程配置、Git 元数据及机器路径。历史 ini 只用于理解配置，不能视为本包部署配置；其中列出的其他插件不在本目录。

源树 HEAD 为 1402707de1a4d52a8d42a2a5fe330f0227a6d015，但 AutoFire.cpp 存在未提交修改；本目录复制的是核查时工作文件，并非该提交的纯净快照。仅在指定源树、工作区相关源码/记录中核查，未联网、未运行游戏、未反汇编或重编译。

## 二进制对应证据与缺口

- 实际 client/95JP.dll SHA256：8186fa30479b45e9bdd7d9ff7d56d7b63ffcde9655c1ec521f6004c9ab5d590d。
- 实际 client/AutoFire.dll SHA256：c184fbfa28183a915b6d4280ec1a781b97c807bc3804f794dc7079eaed7c1c23。
- AutoFire 与源树 Extensions/AutoFire/Release/AutoFire.dll 逐摘要相同。这只证明现存产物相同；未找到将当前未提交源码、工具链、参数与该产物摘要绑定的构建回执，未执行重建比对，不能证明可复现。
- 未找到能绑定上述 95JP 摘要的源码工程/构建回执。GameGaurd 工程默认产出 GameGaurd.dll，GameNative 默认产出 GameNative.dll；名称、接口相近不能证明它们就是 95JP 的源码，也未发现合并/改名为 95JP 的构建入口。两者均作为历史参考。

## AutoFire 双路径与配置来源

1. 历史宿主路径：GameGaurd/GameGaurd.cpp 调用 LoadConfiguredPlugins；PluginLoader.cpp 的 kConfigName **固定为 GameGaurd.ini**，从传入宿主模块所在目录读 [Plugins]。示例 GameGaurd.ini 的 Plugin2=AutoFire.dll。相对插件路径同样以宿主目录解析；先 GetModuleHandleW(文件名)，没有才 LoadLibraryW，然后调用 ClientPatchPluginInit。不能据此断言实际 95JP 读取 95JP.ini，或断言只需改名 DLL 配置就会跟着改名。
2. 本包功能路径：上一级 src/features.cpp 的 LoadAutoFirePlugin 直接拼接 g_rootDir/AutoFire.dll，LoadLibraryW 后解析并调用 ClientPatchPluginInit；不依赖上述 [Plugins] 枚举。WriteAutoFireConfig 会向 g_rootDir/AutoFire.ini 写配置，初始化及保存键盘配置时会调用。该功能源码在 [../src/features.cpp](../src/features.cpp)，不重复复制。
3. AutoFire/AutoFire.cpp 的导出初始化使用 InterlockedCompareExchange(&g_started, 1, 0) 避免同一模块重复启动线程；DllMain 只登记模块并禁线程通知。AutoFireConfig.cpp 的 ConfigurationPath 使用 **AutoFire 模块自身目录/AutoFire.ini**，与宿主 INI 是两套配置。双路径指配置枚举与功能模块直载两条源码调用链，不代表已观察到实际 95JP 同时执行两条路径；若加载不同物理副本，也不能仅靠该标志证明跨模块防重。

实际 95JP 配置文件名/来源及其插件枚举行为仍缺对应源码、构建记录或运行时证据，本次没有补齐此缺口；未为它编造 95JP.ini，未改生产配置。

## 参考构建入口

安装 Visual Studio C++ v143 与 Windows 10 SDK，在本目录运行以下命令（只说明工程入口，本次未构建）：

```bat
msbuild GameGaurd\GameGaurd.vcxproj /p:Configuration=Release /p:Platform=Win32
msbuild Extensions\AutoFire\AutoFire.vcxproj /p:Configuration=Release /p:Platform=Win32
msbuild Extensions\GameNative\GameNative.vcxproj /p:Configuration=Release /p:Platform=Win32
```

根目录 props/targets 保留静态 CRT 设置。工程可供后续独立构建核查，但构建成功也不等于现有 DLL 摘要一致或 95JP 兼容。尚需取得当前 95JP 对应完整源码及构建来源，并对 AutoFire 固定修改、工具链和输入后重建验哈，才可讨论完整可复现闭环。
