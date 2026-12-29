# DNF 本地登录器 v3（自用版）
> **（开源包说明）** 本 README 是开发期的原始说明，提到的一些路径在本开源包里并不存在：`bin\`（编译产物）未随包提供——请按 `scripts\build.ps1` 自己编；`configs\launcher.json` 也未提供——请复制 `configs\launcher.json.example` 并把路径改成你自己的；`data\`、`client-copy\`、`run-*\`、日志等运行期文件同样不在包里。文中形如 `[workspace]\…` 的路径是已脱敏的占位符。完整的编译/配置/运行步骤以仓库根目录的 `README.md` 为准。

> **当前状态（2026-12-25）**：v3 已交付。`bin\dnf-launcher-v0.exe` 双击后打开纯 Go + Win32 主界面（约 960×600），在 v2/v1 的一键起服 + 外部写默认频道 + DX11 默认基础上，新增：**A 崩溃日志**（exe 同目录 `launcher-error.log`，512 KiB 轮转 `.old`，main 与 GUI goroutine 均接入 recover）；**B 脱敏诊断包导出**（`bin\diagnostics\诊断包-YYYYMMDD-HHMMSS.zip`，六个条目，敏感键/账号掩码）；**C 界面排障入口**（「导出诊断包」「打开日志文件」两个按钮、状态行符号 `● ◐ ✕ ○`、程序内版本升 v3）。
>
> 说明：为兼容既有脚本与快捷方式，exe 文件名仍为 `dnf-launcher-v0.exe` / `dnf-launcher-v0-console.exe`，程序内版本已是 v3。完整报告见 `报告-登录器v3-排障与界面优化-20261225.md`；v2 报告见 `报告-登录器v2-界面与一键启动-20261225.md`；v1 报告见 `报告-登录器v1-默认频道打通-20261225.md`。
>
> **DX11 增补（2026-12-25）**：`render.mode` 接到客户端启动参数（`d3d11→--d3d11=1`、`d3d9→--d3d9=1`，默认 d3d11）；界面左栏有「画面渲染」单选（DX11 默认 / DX9 对照），CLI 支持 `--render-mode d3d11|d3d9`。用户已于 2026-12-25 确认游戏内为 DX11，并明确四项 UI 不再追查；详细证据见 `报告-DX11启动-20261225.md`。
>
> 现役 v3 exe：`bin\dnf-launcher-v0.exe` 3,984,384 B SHA-256 `e98c230b5ff3fd35e73d5d6bce50b2a30958f830e6437c8d83da9e5a2dc330d1`；console 版 SHA-256 `33f673a9333623c8f6b71be563169b15d68fb2638d7f3b5d3bb33cc99bd9efc0`（旧 v2 备份在 `..\backup-登录器v3-界面排障优化-20261225\bin\`）。

## 1. 用户怎么用

1. 双击 **`bin\dnf-launcher-v0.exe`**（windowsgui，无控制台窗口）。不带参数默认进入图形界面。
2. 右栏输入账号（任意，例如 `local-stage1`）、密码可留空（当前自有服务端不校验密码；密码只用于界面掩码，不会写入磁盘或日志）、按需勾选「记住账号」。
3. 直接点 **「进入游戏」**即可一条龙（服务端未起会先自动起服务端并等就绪，再起客户端）；也可以先点左栏 **「启动服务端」**，等状态变绿「服务端已就绪（PID …） / 端口 39400 · 39401 · 40629」后再点「进入游戏」。
   - 左栏「画面渲染（传给 DNF 客户端）」默认勾选 **DirectX 11（默认）**（追加 `--d3d11=1`）；要对照旧渲染路径可选 **DirectX 9（对照）**（追加 `--d3d9=1`），选择会在点「进入游戏」时写入当前配置并记 `render_mode_selected` 事件。
   - CLI 临时覆盖：`bin\dnf-launcher-v0.exe --render-mode d3d9`（仅本次运行有效；只带此参数仍进 GUI）；控制台版同理走 `--console`。配置项为 `configs\launcher.json` 的 `"render":{"mode":"d3d11"}` 或 `"d3d9"`，未知值会拒绝启动。
4. 左栏 **「停止服务端」**只停本登录器自己启动的服务端进程；关闭窗口默认会先停掉自己启动的客户端与服务端（如配置 `server.keepServerOnExit=true`，关窗保留服务端，仅供调试）。
5. 客户端运行期间「进入游戏」禁用，不会重复拉起；客户端退出或服务端退出后，界面状态与按钮会自动恢复，必要时手动再点即可。

### 界面长什么样

- 标题：`DNF 本地登录器 v3`；客户区 960×600（外框约 976×639），左右两栏，左 552 深色、右浅色，纯 Win32 控件，无动画、无第三方框架。
- 左栏：`服务端`标题、状态文字（带 `● ◐ ✕ ○` 符号与颜色：`○ 未启动` / `◐ 正在启动服务端…` / `● 服务端已就绪（PID …） / 端口 39400 · 39401 · 40629` / `○ 已停止` / `✕ 启动失败: …`）、`启动服务端`、`停止服务端`、服务端信息（exe 名、数据库、端口）、渲染单选卡、两个排障按钮「导出诊断包」（ID 208，x=36,y=484,w=234,h=36）与「打开日志文件」（ID 209，x=284,y=484,w=234,h=36）、底部 `本地单机模式 · 登录器 v3`。
- 右栏：`账号登录`、账号输入框、`密码（可留空）`掩码框、`记住账号`复选框、大按钮 `进入游戏`、进度状态一行（带上述符号，如 `◐ 正在启动服务端并等待端口…`、`○ 客户端已启动（PID …），等待自动连接默认频道…`、`● 已进入游戏（默认频道已自动选择）`、失败红字 `✕ 含错误码`）、最近日志区（只读，最近 5 条 `launcher-events.jsonl` 摘要）。
- 记住账号：只把账号名写入 `configs\account.json`（`{"name":"...","remember":true}`），**不保存密码**；下次打开自动回填账号并勾选「记住账号」；取消勾选则清空保存的账号。

### 排查 / 控制台版

- 排查时可运行 `bin\dnf-launcher-v0-console.exe`；同一个 exe 加 `--console` 也强制走无界面 CLI。
- 旧 CLI 参数保留：`--config <path>`、`--dry-run`、`--print-plan`、`--no-dialog`、`--hide-window`、`--timeout-seconds N`、`--kill-on-timeout`、`--version`。其中任一旧 CLI 参数或 `--console` 会走原 CLI；仅传 `--config` 不写别的仍进图形界面（方便切换配置）。
- 示例：`bin\dnf-launcher-v0-console.exe --console --dry-run --no-dialog --print-plan --config configs\launcher.json`（仍会探活端口，需要服务端在听）。
- 错误提示：状态栏带 `✕ ` 的红字 + 原有错误弹框（含错误码，如 `E_SERVER_PORTS`、`E_SERVER_READY_TIMEOUT`、`E_SERVER_EXITED_EARLY`、`E_PRIMARY_FORCE_EXE`、`E_PROBE`）；全部细节看日志。
- **崩溃日志**：未处理异常（main 及界面拉起的 goroutine）追加到 exe 同目录 `bin\launcher-error.log`，首行为 `[YYYY-MM-DD HH:MM:SS +08:00] launcher=v3 run_id=<runID> panic: <异常>` 后接堆栈；文件超过 512 KiB 时把当前文件改名为 `launcher-error.log.old` 再新建；只写版本/run_id/异常/堆栈，不写账号密码。界面遇到 goroutine panic 时 FlowStatus 显示 `✕ 遇到内部错误，已写入 launcher-error.log，可点「导出诊断包」反馈`，并记 `launcher_panic_logged {where, error_log}`。
- **诊断包**：点界面「导出诊断包」会同步生成 `<exe目录>\diagnostics\诊断包-YYYYMMDD-HHMMSS.zip`（重名自动加 `-2`、`-3`），zip 内固定六个 UTF-8 条目：`manifest.json`、`config-summary.json`（仅白名单字段）、`events-tail.jsonl`（尾部最多 1 MiB / 200 行，坏行跳过并计数）、`ui-log.txt`、`error-log.txt`（当前日志末尾 64 KiB + `.old` 分段）、`system.txt`。敏感键（含 password/passwd/pwd/token/secret/cookie/authorization/credential）值一律 `***`，`account`/`accountName`/`saved_account`/`login_account`/`account_name` 字符串掩码为首尾字符（如 `l***1`，长度 ≤2 为 `**`）；仅本地写文件、不联网。成功记 `diagnostics_exported {path,size,entries}`，失败记 `diagnostics_export_failed {error}`。
- **打开日志文件**：优先用 `notepad.exe` 打开 `logging.eventsPath`（默认 `launcher-events.jsonl`）；打开失败时用 `explorer.exe` 打开日志所在目录；都失败时在 FlowStatus 显示可手动查看的路径。成功记 `log_file_opened {path,opener}`，失败记 `open_log_failed {path,error}`。

## 2. 怎么换服务端 / 换存档（只改配置，不改代码、不重编）

默认配置 **`configs\launcher.json`**（与 `configs\launcher-routeB.json` 同字节）关键 `server` 段：

```json
"server": {
  "enabled": true,
  "host": "127.0.0.1",
  "channelPort": 39400,
  "gamePort": 39401,
  "channelPortBase": 39501,
  "checkTcp": true,
  "probeTimeoutMs": 1500,
  "exePath": "..\\..\\..\\..\\DNF台改逆向资源\\太初之路客户端逆向\\频道协议P05-运行期观测-20261223\\diag-channelinfo-fix-20261224-0320\\bin\\channelprobe-entry565-module01-a.exe",
  "expectedExeSize": 13662208,
  "expectedExeSha256": "07e4821eba1c3428ebb9675b7fb966da0aa562247c812cd97e8fc23e61ffeb57",
  "cwd": "[workspace]\\work\\server-official-merge\\server",
  "args": ["-config","{channelConfig}","-out","{runDir}","-seconds","{seconds}","-database","{databaseFile}","... 其余约 54 项参数见配置文件 ..."],
  "runDir": "..\\data\\run",
  "dataDir": "..\\data",
  "databaseFile": "..\\data\\characters.sqlite",
  "seedDatabaseFrom": "..\\..\\..\\..\\DNF台改逆向资源\\太初之路客户端逆向\\频道协议P05-运行期观测-20261223\\diag-channelinfo-fix-20261224-0320\\run-module01-amplify-20261224-2300\\characters.sqlite",
  "channelConfigSource": "..\\fixtures\\channel-default-2-33.json",
  "scriptFixtureSource": "..\\fixtures\\script-v5-17gid-cn.bin",
  "seconds": 900,
  "readyTimeoutMs": 60000,
  "keepServerOnExit": false,
  "maxBackups": 5
}
```

- 切换服务端：改 `server.exePath`（及可选 `expectedExeSize` / `expectedExeSha256`，不填哈希则跳过校验）、需要时改 `seedDatabaseFrom` / `databaseFile` / `runDir` / `dataDir`。参数 `args` 是完整数组，支持占位符：`{runDir}`、`{outDir}`、`{database}`、`{databaseFile}`、`{dataDir}`、`{config}`、`{channelConfig}`（= `runDir\channel-default-2-33.json`）、`{scriptFixture}`（= `runDir\script-v5-17gid-cn.bin`）、`{seconds}`、`{channelPortBase}`、`{bindHost}`、`{channelPort}`、`{gamePort}`。相对路径均相对 `configs\` 目录解析。
- 现成对照配置：`configs\launcher-old-channels7.json` 指向 `bin\channelprobe-entry565-phase01-channelinfo-channels7.exe`（SHA `ccae44dc…13a91`）、`data\characters-old.sqlite`、`data\run-old-channels7`，种子 `fixtures\characters.sqlite`（老模板）。启用方式：`bin\dnf-launcher-v0.exe --config "configs\launcher-old-channels7.json"`，或把该配置内容复制到 `configs\launcher.json`。
- 配置加载时严格校验（`server.enabled=true`）：exe 存在且为普通文件、`expectedExeSize>=0`、哈希为 64 位十六进制、`cwd` 目录存在、`args` 为偶数项非空、`runDir/dataDir/databaseFile` 非空、`seconds` 1–900、`readyTimeoutMs` 100–300000、`maxBackups` 0–20、两个 fixture 源存在、`seedDatabaseFrom` 填了就必须存在。
- 每次起服实际流程（全部在 Go 内，不调用 PowerShell，控制台隐藏 `CREATE_NO_WINDOW`）：
  1. 检查 39400 / 39401 / 40629 是否已有监听（`CheckPortsFree`），任一占用即拒绝并报 `E_SERVER_PORTS`，**不杀别的进程**；
  2. 确保 `dataDir` 存在；若 `databaseFile` 不存在且给了 `seedDatabaseFrom` 则复制种子并记 `database_seeded`；
  3. 每次启动把现有 `databaseFile` 复制为 `<databaseFile>.bak-YYYYMMDD-HHMMSS`，只保留最近 `maxBackups`（默认 5）份，记 `database_backup` / `database_backup_rotated`；
  4. 清理并用全新空目录准备 `runDir`（旧的 `events.jsonl` 必须在起服前不存在；遇到本机某些文件系统“子进程删除返回成功但文件仍在”的情况会先把旧目录改名为 `run.stale-<时间>` 再新建，正常系统直接删除重建），复制 `channelConfigSource` → `runDir\channel-default-2-33.json`、`scriptFixtureSource` → `runDir\script-v5-17gid-cn.bin`，写 `runDir\server_launch_args.txt`；
  5. 在 `cwd` 下以隐藏窗口启动服务端 exe（`server.stdout.log` / `server.stderr.log` 重定向到 runDir），写 `server.pid`；
  6. 每 150ms 轮询 `runDir\events.jsonl` 是否出现 `kind=ready`，并对 39400/39401/40629 做 TCP 探活；超时 `readyTimeoutMs` 会杀掉自己启动的服务端并报 `E_SERVER_READY_TIMEOUT`；服务端提前退出报 `E_SERVER_EXITED_EARLY`；
  7. 就绪后写 `runDir\run.json` 并发 `server_ready`（含 `ready_by_events` / `ready_by_ports`）；服务端进程退出时发 `server_stopped`（`exit_code`、`reason` 等）并让界面恢复。

## 3. 数据目录、备份与日志

- `data\`（默认配置 `dataDir`）：持久数据目录。首次启动复制种子为 `data\characters.sqlite`；每次启动前的备份为 `data\characters.sqlite.bak-YYYYMMDD-HHMMSS`（默认最多 5 份）。对照配置用 `data\characters-old.sqlite` 与 `data\run-old-channels7\`。
- `data\run\`（默认）与 `data\run-old-channels7\`（对照）：本次运行输出目录，每次启动清空重建。关键文件：`events.jsonl`（服务端事件）、`server.stdout.log`、`server.stderr.log`、`server.pid`、`run.json`、`server_launch_args.txt`、`channel-default-2-33.json`、`script-v5-17gid-cn.bin`。服务端录制的 `game-*.bin` 请求/回包样本也在其中。
- `launcher-events.jsonl`：登录器事件（JSONL，追加）。界面日志区只显示最近 5 条摘要，完整字段看此文件（可点界面「打开日志文件」）。
  - 界面/账号：`launcher_start{mode:"gui"}`、`config_loaded{config_path,config_sha256,...}`、`account_saved{account,remember}`、`gui_enter_game{account,password_provided,remember}`（**不记密码**）、`account_save_error`、`diagnostics_exported{path,size,entries}`、`diagnostics_export_failed{error}`、`log_file_opened{path,opener}`、`open_log_failed{path,error}`、`launcher_panic_logged{where,error_log}`。
  - 起服：`server_starting`、`database_seeded`、`database_backup`、`database_backup_rotated`、`server_started{pid,exe,exe_sha256,cwd,run_dir,database,args,backups,seeded}`、`server_ready{pid,elapsed_ms,ports,ready_by_events,ready_by_ports,...}`、`server_stopped{pid,exit_code,reason,...}`、`server_error{code,error,...}`（`E_SERVER_PREPARE` / `E_SERVER_PORTS` / `E_SERVER_LOG` / `E_SERVER_CREATE_PROCESS` / `E_SERVER_EXITED_EARLY` / `E_SERVER_READY_TIMEOUT` / `E_SERVER_CANCELLED`）。
  - 进入游戏：`render_mode_selected{source,render_mode,render_arg}`、`server_reuse_existing`（复用外部已在听的端口）、`logininfo_ready{login_account,account_injected,json_bytes,...}`、`channel_route`、`probe_summary`、`plan{render_mode,render_arg,...}`、`client_started{account,pid,args,render_mode,render_arg,...}`、`primary_force_exe_verified`、`primary_force_start`、`memforce_before`/`memforce_module_retry`/`memforce_attempt`/`memforce_applied`/`memforce_done`/`memforce_failed`/`memforce_aborted`、`client_exited`、`launcher_error{code,message}`。
  - 关窗：`gui_close_client_killed`、`gui_close{client_killed,server_stopped,keep_server}`、`launcher_end{mode:"gui",reason:"gui_close"}`。
- `bin\launcher-error.log` / `bin\launcher-error.log.old`：v3 崩溃日志与轮转文件（512 KiB 阈值）；诊断包里的 `error-log.txt` 取当前末尾 64 KiB 并附 `.old`。
- `bin\diagnostics\诊断包-*.zip`：v3 脱敏诊断包，仅在点「导出诊断包」时于本地生成，不上传；不含 `login-info.json` 内容、`account.json` 原文件、`proxy-calls.log`、`characters.sqlite`、exe/dll 或历史备份。
- `proxy-calls.log`：代理 DLL 的 `GLauncherGetLoginInfoJsonStr` 调用记录；`configs\login-info.json` 是配置的登录信息模板，界面输入的账号会在运行时注入为 `{"account":"<账号>"}`（空账号仍为 `{}`）。
- 出错排查顺序：① 界面红字错误码 → ② `launcher-events.jsonl` 最后几条 → ③ `data\run\server.stderr.log` / `server.stdout.log` / `events.jsonl`。常见：
  - `E_SERVER_PORTS`：39400/39401/40629 被占（别的服务端没关，或端口被其他程序占用）；不要杀别人的进程，先停掉自己之前起的服务端。
  - `E_SERVER_EXITED_EARLY`：服务端启动即退；看 `data\run\server.stderr.log`（例如旧 `events.jsonl` 残留会被服务端拒绝，正常由登录器清理）。
  - `E_SERVER_READY_TIMEOUT`：60 秒内未就绪；看 `server.stderr.log` 与 `events.jsonl`。
  - `E_PRIMARY_FORCE_EXE`：`client-copy\DNF.exe` 大小或 SHA 与 `primaryForce.expectedExeSize/expectedExeSha256` 不一致，不会写内存。
  - `E_PROBE`：客户端启动前探活失败（服务端被手动停掉或端口被挡）。
- 代理 DLL / 原件保护：`client-copy\glauncher_sdk.dll`（SHA-256 `59ffc46329a2195a6129e9f9950bd0cb14152099f134c2881d88056caf8d07eb`）为路线 B 代理；原版备份 `client-copy\glauncher_sdk_orig.dll`（`af49b6f9…661c4`）；`client-copy\DNF.exe` 302,080,000 B，SHA-256 `229a74b833ca033111e4941c5d884a1b710b93733ddb7a8df77d6ca7cface1da`。`client-copy` 的 `ImagePacks2/SoundPacks/Music/Video/Fonts` 是指向 F 盘原件的目录 junction，只读引用，不要写这些目录。

## 4. 目录要点

```text
launcher\
├─ cmd\launcher\main.go              入口：参数分流（GUI vs CLI）、CLI 流程
├─ cmd\launcher\gui_session.go       GUI 会话：界面事件、启动/停止服务端、账号、进入游戏、关窗清理
├─ internal\gui                     纯 Go + Win32 主窗口与控件（960×600，无第三方框架）
├─ internal\crashlog                v3 崩溃日志（launcher-error.log，512 KiB 轮转 .old）
├─ internal\diagpack                v3 脱敏诊断包（diagnostics\诊断包-*.zip，六条目 + 白名单/脱敏）
├─ internal\serverctl\serverctl.go   服务端一键启停（端口检查/种子/备份/参数/轮询 ready/只停自己进程）
├─ internal\config                   配置加载/严格校验/相对路径解析（含 server 段与 primaryForce）
├─ internal\memforce                外部写 DNF 主频道全局（模块基址查询带启动瞬时错误重试）
├─ internal\logininfo                路线 A/B 校验；PrepareWithAccount 将账号注入登录 JSON
├─ internal\client / probe / channel / events / ui
├─ configs\launcher.json             默认配置（module01-a.exe + 增幅存档种子 + routeB + primaryForce）
├─ configs\launcher-old-channels7.json  对照配置（channels7.exe + 老存档种子）
├─ configs\launcher-routeB.json      同默认配置（历史保留）
├─ configs\launcher-routeA.json / launcher-routeB-r1a.json  历史试验配置
├─ configs\account.json              「记住账号」保存的账号名（无密码）
├─ configs\login-info.json           登录信息模板（`{}`）
├─ data\                             持久数据：characters.sqlite(+bak-*)、characters-old.sqlite(+bak-*)、run\、run-old-channels7\
├─ fixtures\                         channel-default-2-33.json、script-v5-17gid-cn.bin、characters.sqlite（老模板）
├─ proxydll\ / client-copy\          代理 DLL 源码与客户端工作副本
├─ scripts\build.ps1 / start-server-v0.ps1 / stop-server-v0.ps1（旧 PowerShell 脚本仅保留作参考，界面不依赖）
├─ bin\dnf-launcher-v0.exe           用户双击的 GUI 版（windowsgui，v3）
├─ bin\dnf-launcher-v0-console.exe   排查用控制台版（v3）
├─ bin\launcher-error.log(.old)      v3 崩溃日志与轮转（发生未处理异常时生成）
├─ bin\diagnostics\                   v3 诊断包输出目录（点击「导出诊断包」时生成）
├─ launcher-events.jsonl / proxy-calls.log
├─ run-v0-20261225-0029\ / -0030\   阶段 3（v1）实机证据
├─ 报告-登录器v3-排障与界面优化-20261225.md  v3 排障与界面优化报告
├─ 报告-登录器v2-界面与一键启动-20261225.md  阶段 4 完整报告与证据
├─ 报告-登录器v1-默认频道打通-20261225.md    阶段 3 历史报告
└─ 报告-登录器v0-20261224.md                 阶段 2 历史报告
```

## 5. 构建与测试

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "[workspace]\work\go-migrate-20261224\launcher\scripts\build.ps1"
```

- 便携 Go：`[workspace]\toolchains\go1.26.5\go\bin\go.exe`；`CGO_ENABLED=0`，纯 Go 标准库；输出 `bin\dnf-launcher-v0.exe` 与 `bin\dnf-launcher-v0-console.exe`。
- 测试：`go test -work -count=1 ./...`（`-work` 避免本机 Go 工具清理临时目录的噪声）；覆盖 config、serverctl（参数占位符、端口检查、ready 解析、备份/轮转、备选默认值）、logininfo、memforce（含模块基址瞬时错误重试、超时、进程退出、上下文取消）、client、crashlog（格式/追加/真实 512 KiB 阈值轮转/覆盖 `.old`/超大单次/不可写路径/Recover）、diagpack（六条目/脱敏/明文敏感值 0 次/同名 -2、-3/1 MiB 与 200 行尾部）、gui（StatusSymbol/Decorate）等。
- 当前 v3 产物 SHA-256 见 `报告-登录器v3-排障与界面优化-20261225.md`。

## 6. 已知遗留与下一步

- 界面仍无配置页/配置下拉，切换服务端目前用 `--config` 或替换 `configs\launcher.json`；界面日志区固定显示最近 5 条摘要，完整日志可点「打开日志文件」或直接看 `launcher-events.jsonl`。
- 服务端 `-seconds` 上限 900；到期自动停止后需手动再点「启动服务端」或「进入游戏」，不自动重拉。
- `client-copy` 五个大目录仍是指向 F 盘原件的 junction，长期运行有写回 F 原件的风险；后续应改为隔离副本或只读策略。
- 主频道写入强绑定当前 `DNF.exe` 大小/SHA；游戏更新后需重新确认偏移与哈希；`memforce` 已兼容服务端刚 CreateProcess 时 `CreateToolhelp32Snapshot` 瞬时 `ERROR_BAD_LENGTH`（重试至 `timeoutMs`）。
- v3 崩溃日志与诊断包已由单测覆盖，真实界面点击、真实崩溃触发与游戏内流程按执行卡留给用户本人复测；诊断包中的 `system.txt` 依赖 `cmd /c ver`，拿不到时写 `unknown`。
- DX11 已由用户确认游戏内为 DX11；按用户指示界面四项错位不再追查（见 `报告-DX11启动-20261225.md` 与 `报告-旧登录器RenderMode到DNF开关R2-20261225.md`）。
- 下一步：① 视需要加配置页/服务端下拉；② 把 `client-copy` 大目录改为隔离方案并补 exe 不匹配分支实机测试；③ 视需要加“服务端到期自动重拉/重启”开关；④ 若后续需要反馈排障，优先用 v3 的「导出诊断包」并附 `launcher-error.log`（若存在）。