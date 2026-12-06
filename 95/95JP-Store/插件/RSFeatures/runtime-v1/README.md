# RSFeatures v1 完整运行覆盖包：信息汇总、连发、活跃度

## 先读结论

本包是**针对指定再战魔界客户端基线的完整功能覆盖包**，不是从零可启动的整套游戏客户端，也不是适用于任意 EXE/PVF 的通用插件。16 个运行文件均已列于 `payload.sha256`。不改原服务器地址、不附账号、不替换登录器、不部署服务端。不要把整个开发目录直接覆盖到客户端。

退出游戏，将本包解压在原客户端目录下的独立子目录，双击 `Check.cmd` 只读检查，再双击 `Install.cmd`。也可以把客户端文件夹拖到对应 CMD。安装先备份所有将改变的文件，再复制并逐个验哈；失败日志复制到桌面。`Rollback.cmd` 恢复最近一次安装前文件。安装工具依赖 Windows .NET 2.0/3.5，未安装需先启用该组件；运行DLL本身不要求.NET。未做 Win7 实机兼容性验收。

## 必须匹配的基线

| 文件 | 安装前 SHA256 |
| --- | --- |
| ARAD.exe | `26c0e1db8a0f9be569c116ad4bec6419b075126c9dc68df0bd17dd5185af037f` |
| 95JP.dll | `8186fa30479b45e9bdd7d9ff7d56d7b63ffcde9655c1ec521f6004c9ab5d590d` |
| Script.pvf | `764146674377c82dd808a92d49e15c5dd2799c0856f6373081945cb92ab7f2fe` |

安装工具也接受本包最终 PVF，使重复安装安全。其他 PVF 会被拒绝：研发必须按增量合并，不能覆盖别的服务器内容。EXE 和宿主摘要校验仍保留；并未解除绑定。完整最终摘要见 `verification/report.json`。

## 文件地图（研发与 Agent 入口）

- `client/`：实际安装载荷，包括 ARAD.exe、95JP.dll、从本次源码重建的 RS.dll、AutoFire.dll、完整合并后 Script.pvf、四份磁盘 XUI、七份 NPK。
- `developer/src/`：RS 完整源码与 vcxproj。`developer/build.cmd` 在 VS 开发环境或 vswhere 可用时构建 Release Win32；不生成含本机构建路径的 PDB。
- `developer/tests/verify.cmd`：在 x86 Native Tools 环境运行三组实际函数提取回归，产物在 tests/build。
- `developer/host-reference/`：宿主、GameNative、AutoFire 的参考源码、工程及接口。**95JP 缺少精确源码—成品绑定证据，不能宣称由此复现当前95JP**。详见其 README。
- `developer/Installer.cs`、`developer/build-installer.cmd`：安装、自检、回滚工具源码及 .NET 2.0 编译入口；无 PowerShell 脚本。检查模式不写文件，不产生日志；安装/回滚自动留日志。
- `server-integration/`：C# 服务端相关源码、接入补丁和说明。不是 Go 服务端插件；必须合入目标 C# 工程并按其中说明迁移/记账/奖励邮件，不能拿源码直接覆盖生产服务。
- `pvf-overlay/`：本次 PVF 七个内部路径的实际文件；无需装备/道具 `.lst` 登记，本次没有新增物品 ID。
- `developer/resources/`：原研发资源与图标生成器。实际运行资源以 client 和 verification/resource-map.json 为准。
- `verification/`：资源—帧号映射、运行文件摘要、PVF深检与回归证据。

## 加载链路与服务端依赖

ARAD.exe 导入 RS 导出 `PutRSInfo/ClearRSInfo`，RS 在 DLL 入口异步初始化，先校验 ARAD.exe 和 95JP.dll 摘要，再取 `95JP.dll!ClientPatchGetGameNativeApi`，使用宿主挂载三份磁盘面板、接管 HUD 控件事件。三个入口 ID 是 65001（信息汇总）、65002（活跃度）、65003（连发）。原有四个RS导出保留。

连发由 RS 加载根目录 AutoFire.dll；没有接口时的旧线程兜底不等于完整实现。本包不下发个人 AutoFire.ini、KeyRepeat.ini，不自动改 client.ini。历史宿主还可能按 `[Plugins]` 加载 AutoFire；实际95JP的配置优先级和别名尚缺对应源码证据。若目标另有 Plugins/AutoFire.dll，研发须核对是否双模块加载，不能仅复制多个版本碰运气。

统计/活跃需要配套 C# Native 服务端：AST1帧、ASQ1/ASR1统计请求响应、APP1/APQ2活跃请求、会话关联、数据表与事件记账、奖励邮件。端点沿用目标原配置；本包不附生产地址或密码。文件自检通过不能证明服务器协议已接入。统计请求按单在途串行、合并最新选择、完成后1100ms冷却，防止服务端一秒限流断开。

## PVF 添加位置与控件

所有路径相对于 PVF 根目录，实际文件在 `pvf-overlay/`：

| 内部路径 | 改动 |
| --- | --- |
| ui/hud/hud.xui | HUD父控件0下添加65001/65002/65003；x=429/449/469，y=15，控件20×20，可见图18×18 |
| ui/hud/hud2.xui | 同上；x=415/435/455，y=17 |
| ui/hud/mainmenuwindowver2.xui | 清除重复的自定义菜单入口，避免同ID多处绑定 |
| ui/hud/rsfeatures_keyboard.xui | 内置连发面板；对应磁盘RSFeatures/Keyboard.xui |
| ui/hud/rsfeatures_stats.xui | 内置信息汇总面板；对应磁盘RSFeatures/Stats.xui |
| ui/hud/rsfeatures_activity.xui | 内置活跃度面板；对应磁盘RSFeatures/Activity.xui |
| ui/hud/rsfeatures_hudbar.xui | 兼容入口条，统一到有效底部图标；不代替hud/hud2 |

本轮在独立候选中补入原PVF缺少的三份内置面板，修正兼容HudBar的失效IMG引用。磁盘面板仍是当前加载主路径。连发面板去掉重复背景6499/1000，尺寸642×310；活跃去掉4099，430×424；统计去掉6099，600×488。跨基线合并应保留对方已有子控件，不要整份覆盖其 HUD。

## NPK 路径、IMG与帧号

七份 NPK 都安装到客户端 `ImagePacks2/`。两份为本功能自定义增量，另五份为引用闭包中用到的现有基础贴图，随覆盖包补全，绝不是“新增七套图”。

- sprite_interface_rsfeatures_bottom.NPK：interface/rsfeatures_bottom/{stats,activity,keyrepeat}.img，入口按钮帧0/1/2。
- sprite_interface_privateactivity010.NPK：interface/privateactivity010/rsactivityhalf.img，活跃度面板。
- sprite_interface.NPK：interface/windowcommon.img。
- sprite_interface2_keyoption.NPK：interface2/keyoption/keyoption.img。
- sprite_interface_actionpointsystem.NPK：interface/actionpointsystem/actionpointsystem.img。
- sprite_interface2_hud.NPK：interface2/hud/hud.img、menu_iconver2.img、menu_iconver2_cn.img。
- sprite_interface2_cs_shop_cs_privilege.NPK：interface2/cs_shop/cs_privilege/privilege_teleport.img。

精确到每个控件 ID、IMG、NPK 和帧号的816条引用在 `verification/resource-map.json`，不要从NPK名字猜帧号。此前研发说明“四份NPK”不准确，本包已按真实引用闭包重核。

## 验收状态与限制

已完成：Release Win32构建；统计节流/分辨率重开/HUD绑定三组回归；七个PVF路径逐个回读；PVF深检1594561条、字节无损往返、解码失败0；816条资源引用与帧号检查。

安装/回滚测试结果另见 `verification/install-test.json`（仅在该文件存在且通过时成立）。旧HUD点击、面板和resize此前有用户实机验收；**本次重建RS、完整PVF和最终打包组合尚未游戏内验收**。需在隔离客户端验收：三入口、ESC关闭/重开、切分辨率、连续快速切换统计、活跃刷新/领奖、前台连发、聊天输入保护、服务端断开提示与回滚。不要自动启动游戏或把文件检查等同实机成功。

本包保留固定EXE/宿主兼容约束，不能作为任意95JP/90CN客户端通用版。没有改线上服务器、没有覆盖当前玩家客户端、没有修改原登录器或注册配置。GitHub连接失败时仅本地交付，不声称已上传。

## GitHub运行包下载

完整二进制、PVF与NPK放在 [Release](https://github.com/skyhen/95JP-Store/releases/tag/rsfeatures-runtime-v1-20261206)，请下载ZIP；Git源码目录不是可直接安装的完整运行包。
