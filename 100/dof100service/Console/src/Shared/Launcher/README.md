# 内置精简启动器（MiniLauncher）

本目录的 WeGame 客户端启动逻辑由控制台和玩家登录器共用，直接编译进各自的可执行文件。

控制台点击“启动游戏”时，会用隐藏的 `--launcher <客户端目录>` 模式拉起自己；子进程执行本目录的 `MiniLauncherHost.Run`，通过重定向输出把日志送回控制台。界面不再需要“精简版启动器 DLL”路径设置。

本启动器只做“能进游戏并正常切换城镇/区域”所需的最小客户端改动：

- 不启动成品 `ClientHost`，不加载 `ClientEnhancement`、`DnfCapture` 或任何客户端插件。
- 不加载、不查找、不依赖 `DNF100CN.Launcher.Kernel.dll`；TCLS、回环频道和 native-notify 全部由本目录代码与内嵌 payload 完成。

## 启动流程

1. 控制台确认服务端已运行，且 `127.0.0.1:7001` / `127.0.0.2:7001`、`10019` 已就绪，当前没有旧 `DNF.exe`。
2. 启动器校验固定客户端三个文件：

   | 文件 | 固定 SHA256 |
   | --- | --- |
   | `DNF.exe` | `F8AAF5D94DEA0D2AFB33CDD48530683EDB156585042D2B1FC83393584432BE60` |
   | `DNFBase.dll` | `925794A3AD50535C022FE7EF5789E5B1031EB83A960781260AAE90785F9957C0` |
   | `TenProxy.dll` | `8E6C978EE255996FCBBE235EDFD502DEB5BAF3D5210A3130AEF98BA3D66E0FA3` |

3. 检查图片和音效索引，然后用匹配客户端同款票据和环境变量启动 `DNF.exe`（默认客户端目录 `D:\WeGameApps\DNF100`，可在控制台修改）。
4. 在 DNF 进程内安装 5 个 TCLS 字段桩（16 KiB 代码块分配在 `DNF.exe+0x10000000` 附近，字符串写入函数 `DNF.exe+0x12C3D0`）：

   | 用途 | 调用点 RVA |
   | --- | --- |
   | Login（服务器 IP / 端口 / `01`） | `0x2FB6E15` |
   | Text（`0`） | `0x2FB6E2A` |
   | Crypto（票据令牌） | `0x2FB6E39` |
   | FetchTail（`1984`） | `0x2FB6E49` |
   | Tail（`9n2b1c8r3w7y`） | `0x2FB6FD5` |

5. 将 `DNF.exe+0x364736F` 的回环地址排除分支 `0F85EB010000` 改成 6 个 `90`，放行 `127.0.0.2` 频道选择。
6. 跳过音效包逐条大小检查：`DNF.exe+0x49F5088` 改为 `BF02000000EB42`，`+0x49F50E2` 改为 6 个 `90`。原逻辑读 `audio.xml` 时会把 NPK 开关约 3.7 万次。只改内存；对不上原始字节或窗口出现 1 秒后仍没装上就跳过，不影响进游戏。代价是音效包损坏时启动阶段不会提前发现。
7. 等 DNF 连接游戏端口 `10019` 后安装内置 native-notify 补丁。

## 图片和音效资源索引

控制台和外网登录器共用 [NpkIndexCache.cs](NpkIndexCache.cs)。启动前分别检查 `ImagePacks2/NpkIndex.etc` 和 `SoundPacks/NpkIndex.etc`，缺少音效目录时跳过该项。同目录已运行游戏时，多开流程跳过索引准备。`minilauncher.log` 分别记录两类索引的检查或生成耗时，不包含游戏加载时间。

37.9.13 的索引文件开头是两个小端 32 位长度，分别表示原始目录和编码后的压缩流。目录逐包存放记录数、带字节长度的相对路径，再逐条存放带字节长度的资源名、偏移和大小。包按 `OrdinalIgnoreCase` 排序，保留包内顺序、同名资源和零长度记录。路径以 `ImagePacks2/` 或 `SoundPacks/` 开头，偏移相对 NPK 文件开头。原始资源保持不变。

各目录独立加锁，使用各自的 `NpkIndex.etc.s9a1` 记录包名、大小和修改时间组成的指纹及索引摘要。图片指纹规则沿用 v3.1.0。已有索引缺少匹配记录时保留原文件，强制重建和清除也不会覆盖或删除它。`NpkIndex.s9a1.off` 仅停用所在目录的索引，下次准备时移除该目录的自有索引。按钮和命令行用法见[登录器说明](../../../Login/README.md)。

启动器按目录同步生成，单包目录上限 32 MiB，单份展开索引上限 128 MiB。重建时先移除过期的自有索引。包头校验失败、包名含非 ASCII 字符或生成期间资源包发生变化时，该目录回到客户端扫描。若文件占用或权限问题导致无法安全更新已有索引，启动器会报错并中止启动。测试入口为 [Tool/Test-NpkIndex.ps1](../../../Tool/Test-NpkIndex.ps1)。

## 内置 native-notify 补丁

安装结果与成品登录器调用 `DNF100CN.Launcher.Kernel.dll` 后留在客户端内存里的结果逐字节一致：

- 分配 11 个私有可执行块（合计 57,344 字节，`PAGE_EXECUTE_READ`）：

  | 地址 | 大小 | 用途 |
  | --- | --- | --- |
  | `0x155000000` | `0x3000` | 主接收适配；挂钩点 `0x3A5EE2B` 的调用目标 |
  | `0x155010000` | `0x1000` | 普通选图权限适配 |
  | `0x155020000` | `0x2000` | 副本指定请求普通上报 |
  | `0x155030000` | `0x1000` | 贴图/音效/视频资源绝对路径适配 |
  | `0x155040000`～`0x1550A0000` | 各 `0x1000` | 内部代码/转接块（7 个） |

- 改写 39 处客户端代码：28 处 `call`/`jmp` 指向上面的块（含主挂钩 `0x3A5EE2B` → `0x155000000`），11 处原地条件/写宽度修正。完整 RVA 与改写前后字节在 `NativeNotifyPayload.cs`。
- 块数据内嵌在 `DnfConsole.dll`（资源 `MiniLauncher.NativeNotify.Blocks.bin`，SHA256 `b32c680c66e53e339cacb757758bafe757481adfb7c5c8d27f40f8d2caf02c8d`）。block 0 的 opcode 放行名单在成品内核输出基础上追加了组队用的 class0 6/7/8/10/11/26 与 class1 10/11/14/121/166/1396（2026-12-16，补丁脚本逻辑：两处名单末尾跳转改为先跳到 0x2420/0x2470 新增比较）。安装前逐处核对原始字节，任一处不符即中止；写入时挂起进程，失败会恢复已写补丁并释放已分配块，写入后回读校验。要求 DNF.exe 映像基址 `0x140000000`。
- **来源与版本边界**：该 payload 来自成品 Kernel 在固定 WeGame 客户端上实际写出的 11 个块和 39 处改写（在同一进程应用 Kernel 前后做只读转储对比得到），不是逐行重写的独立实现。客户端版本变化后必须重新导出并更新固定哈希。

## ACE-PBC 空闲崩溃补丁

`ACE-PBC-Game64.dll` 在进入游戏数分钟后加载，其 `+0x190B9` 的 5 字节尾跳转会进入一个尚未初始化的临界区，导致客户端在站街等无操作场景下随机时间崩溃（崩溃栈为 `ntdll` ← `ACE-PBC-Game64.dll+0x56173`）。

- ACE 在启动阶段校验文件，预改磁盘文件会被拦下；模块加载时又不一定触发加载通知，纯内存轮询可能赶在首次回调之后。启动器因此先在启动前恢复原版，等游戏连上 `10019` 后再把 `+0x190B9` 写成 `C3 90 90 90 90`（直接返回），后台 `--ace-watch` 退出时还原原版。
- 仍保留 `LdrRegisterDllNotification` 和模块表轮询作为内存兜底：发现模块时先挂起游戏，再改写 `+0x190B9`。日志会记录 `ACE-PBC file patch at 0x184B9`、`ACE-PBC callback already patched`、`ACE-PBC callback patched in memory at ...` 或 `... at DLL load`。
- 启动器同时关闭 `DNF.exe+0x38EC7F8` 的非法参数自毁处理器（改成 NOP），避免客户端收到不规整数据时直接退出。

## 与启动器相关的服务端配置

本启动器面向已对齐的原生客户端方案，服务端必须保持：

- `Server:AliasAddresses = ["127.0.0.2"]`
- `Server:ChannelAddressWidth = 32`
- `Server:NativeGameCodec = true`

票据中的服务器地址直接使用 `127.0.0.2`，与成品一致。服务端若改回旧的 plaintext/16 字节频道方案，本启动器不能工作；频道 IPv4 字段宽度和游戏包体 codec 由服务端配合，启动器不做这两项客户端修改。

## 多开（`--multi`）

2026-12-25 从脱壳产物 `DNF100-20261224` 的 37.9.13.0 `DNF.exe` 定位到客户端的两道单实例闸门。只在 `--multi` 启动的新 DNF 子进程里改内存，原文件、旧进程都不动：

| 位置（RVA，基址 0x140000000） | 原始字节 | 改后字节 | 作用 |
| --- | --- | --- | --- |
| `0x5028D7A` | `48 85 C0 74 10` | `48 85 C0 EB 10` | WinMain 开头 `FindWindowW(窗口类)` 命中后“前置旧窗口并 return 0”的分支改成永远走没找到 |
| `0x4FBF6B6` | `3D B7 00 00 00 0F 84 B1 00 00 00` | `3D B7 00 00 00 90 90 90 90 90 90` | `CreateMutexW(0,1,"dbefeuate_ccen_khxfor_lcar_blr")` 后 `GetLastError()==183` 就返回 0 的分支整条改为 NOP，继续初始化 |

- DNF 启动是一个壳进程再起同路径的游戏子进程（约 3 秒后）；两处代码要到启动约 8 秒后才解密出来。启动器每轮循环在 TCLS 前先查这两段字节，只认原始字节或已打补丁字节，两份都打上才记 `Multi-instance: client single-instance gates bypassed in PID ...`。之前出现 `window gate is not unpacked yet` 是正常等待；对不上原始字节（其它客户端版本）就不写。
- 只读/写这两处：不关旧进程的互斥体句柄、不隐藏旧窗口、不修改磁盘 `DNF.exe`。闸门判断本身没有别的副作用，打完后第二个客户端照常走自己的窗口、TCLS、回环和 native-notify 流程。
- 账号模式（HTTP 7000）的本机服务端会在选角前就切到频道游戏口（10001-10500，例如 10034），不再停在 10019。`WaitForGameConnection` 因此也把“本机 10001-10501 的 ESTABLISHED 连接”当作接入游戏的信号，避免账号模式漏装 native-notify。
- 开关：控制台「设置 → 允许多开」；玩家登录器登录页「多开」。两者都通过 `GameRun(..., multi: true)` 给 `--launcher` 加 `--multi`。玩家登录器多开时保留前面账号的 `ChannelGateway`，在“游戏运行中”页提供“继续多开 · 登录其他账号”。控制台允许在游戏运行时继续点“进入游戏”登录其它账号。
- 服务端仍按账号维护 `_active` 会话；同一账号后登录会把前一个会话顶掉，**多开必须使用不同账号，同账号换角色也会顶号。**

## 运行与日志

- 正常使用：`DNF控制台.bat` → “启动游戏”。控制台启动隐藏子进程，子进程的 stdout/stderr 会实时显示在控制台日志里。
- 启动器详细日志：`minilauncher.log`，位于 `DnfConsole.dll` 同目录；经 `DNF控制台.bat` 启动时为 `artifacts\DnfConsole\minilauncher.log`。
- `--skip-native-notify` 仅用于排查（会跳过切区补丁，传送门不可用）。`--kernel` 已移除；启动器不再查找或加载任何 Kernel DLL。
- 只支持当前固定 WeGame 构建（`DNF.exe` 哈希见上）；客户端更新后需重新导出 native-notify payload、更新固定哈希并重新验证 TCLS 调用点。

## 验证记录

- 历史对比验证：同一进程内应用成品 Kernel 前后，镜像恰好变化 39 处代码字节、新增 11 个可执行块；使用本启动器启动后再次转储，39 处代码字节和 11 个块与 Kernel 的结果逐字节一致；DNF 进程内没有加载 `DNF100CN.Launcher.Kernel.dll`，启动器退出码 0。
- 2026-12-15 集成回归（控制台 v2.5.0，内置启动器通过 `--launcher` 子进程运行）：
  - `00:57:06` 校验 `DNF.exe` / `DNFBase.dll` / `TenProxy.dll` 通过并启动游戏；
  - `00:57:13` TCLS 安装成功，`00:57:13` 回环频道放行；
  - `00:58:06.700` 检测到 DNF 连接 `10019`；
  - `00:58:06.713` `Native-notify: built-in payload installed (no kernel DLL); blocks=11 patches=39`；
  - `00:58:06.714` `SUCCESS: TCLS, loopback and native-notify patches are installed. The game keeps running; this launcher can be closed.`
- 2026-12-16 站街稳定性：通过控制台“进入游戏”启动并进入城镇后保持不动，连接后自动写入 ACE-PBC 兼容字节；约 7 分 45 秒模块加载时记录 `ACE-PBC callback already patched`，进程继续存活到 12 分钟以上；停止游戏后文件恢复为原版 `E9A2D00300`。

## 相关源码

- `Program.cs`：启动、校验、TCLS/回环补丁、等待游戏连接、调用 native-notify。
- `NativeNotify.cs`：校验并写入内置 native-notify payload；记录安装回执。
- `NativeNotifyPayload.cs`：11 个块与 39 处改写的地址/期望字节/哈希表。
- `native-notify-blocks.bin`：内嵌 payload；由 `Shared.props` 以 `EmbeddedResource` 编入。
- `../Support/GameRun.cs`：`--launcher` 隐藏模式入口；启动隐藏子进程、转发日志、翻译成进度、判断退出码。
