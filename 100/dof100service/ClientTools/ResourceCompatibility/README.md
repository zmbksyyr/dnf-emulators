# 客户端资源路径兼容

当前工具同时提供100级经验兼容：在匹配身份和原字节校验后，将启动器的两处EXP32 shim恢复为原生U64读取，与服务端actor Mode1/3及NOTI37的64位累计经验布局配套。补丁失败按已有暂停、复验及回滚流程处理。资源启动就绪要求贴图、音乐、音效和经验四项均完成；旧工具不能搭配当前U64服务端。此项自动验证覆盖原始字节、旧shim、坏签名与失败恢复，不代表游戏内经验条已验收。

本模块将本工作区原 `ClientCompatibility/TexturePaths100` 中已使用的贴图、音乐兼容源码纳入 S9A1，并增加 SoundPacks 音效兼容。历史目录保留，不同步。沿用仓库的[来源与第三方通知](../../THIRD_PARTY_NOTICES.md)，此迁入不赋予额外许可。

客户端工作目录可被配套组件改到 `AntiCheatExpert/InGame/x64`。旧工具覆盖 ImagePacks2 与 Music，但音效管理器仍保留相对 SoundPacks 归档名；重新打开归档或读取音效时会找错目录。新工具分别覆盖音效目录初始化、归档 CreateFileW 和 CRT 宽字符 fopen 调用，使用固定客户端绝对前缀。仅 SoundPacks 相对前缀会被补全，绝对路径及其他资源路径直接委托原函数。原参数、调用约定、解码、音量及前后台静音逻辑均保留。

客户端 SHA256 固定在 Program.cs；代理启动器 SHA256 由项目的 DelegateLauncherSHA256 编译属性登记，FMOD 固定在 MusicAbsolutePathCompatibility.cs。目标为固定 C1 客户端，音效三个调用 RVA 为 `3A7DF79`、`51B3A09`、`5066C8B`。去保护 AF 映像的同地址原字节、目标函数及存活 C1 快照交叉核对；这不是对任意同名客户端的支持。三个原调用及目标函数签名完整匹配后，暂停本次启动的已归属客户端并安装。失败按逆序回滚；无法证明完整恢复时不恢复未知入口执行，复核路径、PID 和创建时间后关闭该目标；关闭失败保持暂停并返回错误。

源码中的 stub 由三个 Python 生成器生成，注释记录统一为 UTF-8/LF 的生成器 SHA256。根目录最多 512 个 UTF-16 单元；路径缓冲最多 1023 个单元，越界回到原函数处理。编译和运行不依赖 Python；重新生成需要 keystone-engine 0.9.2，已有机器码测试使用 Python 标准库与 Windows x64 API。

普通使用从仓库根成对构建并安装：

```powershell
.\Tool\Commands\BUILD_CLIENT_TOOLS.bat -ClientDirectory '<完整客户端目录>'
```

入口先编译 [DNF100Launcher](../Launcher/README.md)，将实际 EXE 的 SHA256 通过 `DelegateLauncherSHA256` 编译属性写入本工具，再执行 `--self-test` 并生成完整文件清单。省略客户端目录时仅构建候选，不部署。单独编译本项目未指定该属性时沿用旧启动器固定哈希；这种候选不能任意搭配重新编译的启动器。

在统一入口输出的候选上验证机器码，报告写入本机 `Work`：

```powershell
& '<候选目录>/ResourceCompatibility/DNF100ResourceLauncher.exe' --self-test
python ClientTools/ResourceCompatibility/Test-NpkAbsolutePath.py
python ClientTools/ResourceCompatibility/Test-MusicAbsolutePath.py --report Work/AudioSfx/music-wrapper-tests.json
python ClientTools/ResourceCompatibility/Test-SoundAbsolutePath.py --report Work/AudioSfx/sound-wrapper-tests.json
```

统一入口将完整候选安装到客户端 `LocalTools/SourceBuilds/<BuildId>`，核对文件清单后原子更新 `LocalTools/source-tools.local.json`。此前版本保留，旧指针备份为 `source-tools.previous.local.json`；回滚时关闭本客户端，将备份指针恢复到当前指针。由[共享选择脚本](../Resource-Launcher.ps1)校验清单并选取成对工具；固定旧包仍支持 `LocalTools/DNF100Launcher.exe` 与 `LocalTools/ResourceCompatibility/sound-v1`。正常启动入口要求贴图、音乐、音效和经验四项补丁均安装后才报告 RESOURCE_STARTUP_READY；此标记证明安装，不能代替游戏内声音验收。

工具只跟踪本次代理新建的匹配客户端，不附加已有游戏。首次音效索引读取失败可能留下缺失元数据，改路径不会重新生成这些条目，部署后须从正常入口重新启动一次。即使是新进程，签名轮询也不等于证明赶上全部首次加载；用户仍需验收菜单、攻击、技能音效、切回前台及副本回城音乐。音效不恢复时保留 texture-path-latest.log 和插件只读音频诊断，继续核对初始化时序，不直接调用未知重初始化函数。

音效兼容的既有分析使用匹配文件原始字节、Capstone、运行时只读状态和文件打开夹具交叉核对；当时 REA/Ghidra provider 因 JDK/运行环境不满足未成功，不能视为已有 Ghidra 分析结果。原始证据保存在仓库外，不随源码交付。自动测试不访问游戏或玩家库；客户端声音验收仍需用户完成，未观察时为 NOT_OBSERVED。
