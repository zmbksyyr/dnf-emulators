# RSFeatures：账号统计、每日活跃度与按键连发（研发交付）

## 先读结论

本目录是从 2026-12-06 本次实现中提取的**源码与资源增量包**，不是独立游戏客户端，也不会自动修改玩家文件。包含 RS.dll 完整可编译工程、三组源码提取回归、面板 XUI、PVF 内部文件、四个相关 NPK、统计/活跃度 C# 服务端源码及最小接入补丁。Agent 从 `AGENTS.md` 开始；资源细节见 `PVF与NPK接入.md`；服务端见 `server/README.md`。

- 本包用于 95JP/ARAD 宿主。**不是当前 Go 90CN 服务端的直接插件**；服务端代码依赖仓库 `Server/DfoServer` 的 C# / SQLite 架构。
- 客户端源码不是通用 SDK：既调用 GameNative API，也依赖宿主私有布局和 EXE 地址。不要仅删除 SHA 校验来“适配”其他版本。
- 已实机确认：HUD 三入口可点击、窗口布局、ESC 后调整分辨率不误重开。
- 最新统计请求合并/串行/1100ms 冷却修复：独立构建和回归通过，已安装候选，但**仍待游戏内快速切换与刷新验收**。构建通过不等于实机验收。
- 本包不包含完整 PVF、ARAD.exe、95JP.dll、AutoFire.dll、数据库、账号配置、日志或旧版 DLL 备份。

## 目录地图

| 路径 | 用途 |
| --- | --- |
| `src/RS.vcxproj` | VS2022 v143，Win32 DLL 工程，C++17，Windows SDK 10 |
| `src/features.cpp` | 宿主绑定、窗口生命周期、HUD 订阅、统计/活跃协议、连发设置 |
| `src/RS.cpp`、`RS.def` | RS 导出兼容层与原生功能启动 |
| `src/keyboard_ids.h`、`panel_ids.h` | 控件 ID 定义，改 XUI 时同步核对 |
| `src/hud_icons.h` | 已嵌入图标数据；无需外部生成器即可编译 |
| `resources/client/` | 按客户端根目录保留相对路径的面板和 NPK |
| `resources/pvf-overlay/` | 按 PVF 内部相对路径保存的完整参考文件，不是磁盘普通目录覆盖指令 |
| `resources/pvf-additions.json` | 两套 HUD 的实际新增 XML 节点与父位置 |
| `resources/npk-map.json` | NPK 文件名 → 包内 IMG 路径 |
| `resources/resource-map.json` | 三面板和 HUD 文件的图像引用与入口控件索引 |
| `server/new/`、`server/integration.patch` | 服务端新增源码和已有文件的最小接入差异 |
| `tests/` | 从交付 `src/features.cpp` 提取真实函数的三组回归 |
| `MANIFEST.sha256` | 全部交付文件的 SHA256；自身不纳入自身摘要 |

## 构建与测试

需要 Visual Studio 2022/Build Tools（v143 x86 C++ 工具链、Windows 10 SDK）和 Python 3。包根目录执行：

```bat
build.cmd
tests\verify.cmd
```

脚本先使用已有开发者命令行，否则由 vswhere 定位 VS。产物为 `build/bin/RS.dll`。这是 **Win32/x86**，不要改为 x64。构建目录不提交。可手动运行：

```bat
msbuild src\RS.vcxproj /t:Rebuild /p:Configuration=Release /p:Platform=Win32
```

回归覆盖：统计请求合并、单请求在途、冷却、过期结果、失败状态、队列失败、缺失 endpoint、tick 回绕；ESC 后关闭状态与分辨率重建；三 HUD 绑定、重复同步幂等、控件重建、错误 owner 和 SharedPtr 释放。它们是隔离函数级测试，不启动游戏、不替代 UI 与服务器集成测试。

## 兼容性和宿主依赖

源码 `FeatureThread` 当前接受：

| 模块 | 完整 SHA256 |
| --- | --- |
| ARAD.exe | `26c0e1db8a0f9be569c116ad4bec6419b075126c9dc68df0bd17dd5185af037f` |
| 95JP.dll | `8186fa30479b45e9bdd7d9ff7d56d7b63ffcde9655c1ec521f6004c9ab5d590d` |

95JP.dll 必须导出 `ClientPatchGetGameNativeApi`，还依赖其窗口工厂、类复制和 allocator 布局。`Jp(offset)` 是相对宿主模块偏移；EXE 首选基址为 `0x400000`，相关函数按 `g_arad + (preferredAddress - 0x400000)` 重定位。HUD owner vtable `0x5583930`、控件查找 `0x2DE2F80`、事件订阅 `0x3C934A0` 只适用于上述 EXE 身份；不要当成任意客户端通用地址。功能 DLL PIN 后不能在同进程强行卸载更换，修改后退出游戏再替换。

连发设置会读写 `RSFeatures/KeyRepeat.ini` 与客户端根目录 `AutoFire.ini`，尝试加载根目录 `AutoFire.dll` 并调用 `ClientPatchPluginInit`；底层连发依赖宿主的 AutoFire 能力，不能把本包当成其源码替代品。日志在 `RSFeatures/rs-features.log`，对外分享先脱敏。

## 本次关键修复

1. HUD 控件不能仅有图片：`SyncHudEntries` 对真实 owner 的三个按钮订阅事件，正确释放临时 SharedPtr；宿主重建 HUD 后重新绑定，重复同步不重复订阅。
2. `ReopenPanel` 以 `IsOpen` 查询宿主真实注册状态，不能靠缓存判断。ESC 已关闭的面板不会因 resize 被重新打开。
3. 服务端统计每会话限流 1 秒。`QueryStats` 只计划最新选择，`PumpStatsQuery` 串行派发；完成后至少等待 1100ms，旧结果不覆盖新筛选，失败状态不持续显示“正在识别”。不要退回“每次点击立即发包”。
4. `POPUPWINDOW` 已带面板底板，删除重复背景：Keyboard 的 6499/1000、Activity 的 4099、Stats 的 6099；对应面板尺寸 642×310、430×424、600×488。

## 接入、验收和回滚

1. 备份目标 RS.dll、四个同名 NPK、RSFeatures 目录和原始 PVF；先核对模块 SHA 和窗口/控件 ID 冲突。
2. 服务端按 `server/README.md` 集成并专项验证；没有对应协议时不要把“无数据”包装成成功。
3. 按 `PVF与NPK接入.md` 合并增量到**独立候选 PVF**，不直接覆盖玩家原包；拷贝 `resources/client/` 到候选客户端根目录，安装本地编译出的 RS.dll。
4. 游戏内验证：选角不显示错误入口；城镇三按钮分别开正确面板；重复点击/开关/ESC；切换分辨率；统计连续切换今日/本周/累计和角色范围、刷新、失败恢复；活跃进度与领奖防重放；按键连发设置保存和实际触发。
5. 失败先退出客户端，整组恢复原 DLL、PVF 和资源。数据库迁移后回退必须使用原备份或兼容回退方案，不能删除真实奖励数据。

本次重新从整理后的源码 Release Win32 构建，0 错误/0 警告；三组隔离回归通过。服务端补丁可应用性单独验证，不因此声称本轮已重新运行服务端全量测试、已部署或已完成最新游戏验收。文件身份和资源清单见随包摘要。
