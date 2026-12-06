# PVF、XUI 与 NPK 接入位置

## 1. 范围与禁止事项

这里的 `resources/pvf-overlay/` 是 **PVF 内部相对路径**。用支持当前 PVF 的工具导入独立候选，不是把目录放在游戏根目录就能生效。本包不提供完整 PVF，也不新增物品/装备/技能 ID，因此无需新增 `.stk/.equ/.lst` 注册；新增的是 UI 文件和控件 ID，必须检查原包冲突。

完整 HUD/主菜单文件只是本次基线参考，目标包有别的功能时必须按节点合并，不可整文件覆盖。保留 XML 声明、原始编码、已有控件及父子层级，不翻译引擎属性名。

## 2. PVF 内文件与添加位置

| PVF 内部路径 | 操作与位置 |
| --- | --- |
| `ui/hud/hud.xui` | `ROOT/CONTROL` 中添加隐藏探针 5099 和三个 CNButton 65001/65002/65003；具体完整属性见 `resources/pvf-additions.json` |
| `ui/hud/hud2.xui` | 同上，是另一套 HUD 布局，不能只改其中一个 |
| `ui/hud/mainmenuwindowver2.xui` | 清除旧功能入口 65001/65002/65003/65011，防止与新 HUD 重复；保留其他菜单按钮。交付完整参考文件用于对照 |
| `ui/hud/rsfeatures_keyboard.xui` | 新增/更新连发面板，与磁盘 `RSFeatures/Keyboard.xui` 同内容 |
| `ui/hud/rsfeatures_stats.xui` | 新增/更新统计面板，与磁盘 `RSFeatures/Stats.xui` 同内容 |
| `ui/hud/rsfeatures_activity.xui` | 新增/更新活跃面板，与磁盘 `RSFeatures/Activity.xui` 同内容 |
| `ui/hud/rsfeatures_hudbar.xui` | 兼容入口面板资源，从真实 PVF 提取后仅将缺失的 RsIconKey/Stats/Active 引用改为本包 bottom 图标；未修改玩家原包，此兼容路径调整尚待实机验证；不额外叠放第二组三按钮 |

磁盘覆盖面板由 `MountPanel` 接入；HudBar 的加载注释明确依赖 PVF。不要只交付磁盘 XUI 而遗漏 PVF 兼容资源。

### HUD 控件值

| ID | 用途 | hud.xui 坐标 | hud2.xui 坐标 |
| --- | --- | --- | --- |
| 5099 | 隐藏 HUD 存在探针，非用户按钮 | -100,-100，1×1 | -100,-100，1×1 |
| 65001 | 账号统计 | 429,15 | 415,17 |
| 65002 | 每日活跃度 | 449,15 | 435,17 |
| 65003 | 按键连发 | 469,15 | 455,17 |

按钮控件 20×20，IMG 实际可见图标18×18；四态索引 Up=0、Over=1、Down=2、Disable=3。`pvf-additions.json` 保存实际 XML 节点，`parent=ROOT/CONTROL`，插入在该父节点闭合前。若同 ID 已存在，核对用途后更新，不重复添加。探针隐藏且禁用，贴图引用原包 `interface2/HUD/hud.img`，不能删掉对应原生资源。

### 面板去重背景

- Keyboard：移除重复背景控件 6499、1000，保留原生 POPUPWINDOW 底板，642×310。
- Activity：移除重复背景 4099，430×424。
- Stats：移除重复背景 6099，600×488。

其他控件 ID 以 `src/keyboard_ids.h`、`src/panel_ids.h` 和随包真实 XUI 为准，不凭说明臆造。若其他插件已占用同 ID，必须同时调整源码与 XUI 并重新验收。

## 3. 客户端根目录安装路径

```text
<客户端根目录>/RS.dll                       # 自行编译产物
<客户端根目录>/RSFeatures/Keyboard.xui
<客户端根目录>/RSFeatures/Stats.xui
<客户端根目录>/RSFeatures/Activity.xui
<客户端根目录>/RSFeatures/HudBar.xui
<客户端根目录>/ImagePacks2/sprite_interface_rsfeatures_bottom.NPK
<客户端根目录>/ImagePacks2/sprite_interface_rsfeatures_layout.NPK
<客户端根目录>/ImagePacks2/sprite_interface_rsfeatures_native.NPK
<客户端根目录>/ImagePacks2/sprite_interface_privateactivity010.NPK
```

## 4. NPK 与 IMG 引用

| NPK 文件 | IMG 引用/职责 |
| --- | --- |
| `sprite_interface_rsfeatures_bottom.NPK` | `interface/rsfeatures_bottom/stats.img`、`activity.img`、`keyrepeat.img`，各4帧，HUD三按钮 |
| `sprite_interface_rsfeatures_layout.NPK` | `interface/rsfeatures/key_slot.img`，连发按键格 |
| `sprite_interface_rsfeatures_native.NPK` | `interface/rsfeatures_native/` 下键帽、按键、页签、关闭按钮、面板及进度等资源；完整包内文件见 `npk-map.json` |
| `sprite_interface_privateactivity010.NPK` | `interface/privateactivity010/privateactivity010.img`，活跃度面板原生贴图依赖 |

NPK 索引可能包含 `sprite/` 前缀，而 XUI 的 ImagePack 不写该前缀，这是引擎路径约定，不要因此重命名 IMG。每个 XUI 的 `imageIndex`、`UpImg/OverImg/DownImg/DisableImg` 即实际帧号；完整 XUI 是帧号权威，不能笼统把所有贴图都改成 HUD 的0–3。底部按钮NPK为本次生成资源，其余为实际客户端中被面板引用的依赖文件，不声称其全部内容由本次新绘制。

## 5. 回读验收

1. 核对7个 PVF 内路径均存在并能解析；两套 HUD 各自只能有一个5099和三个新入口 ID。
2. 确认主菜单旧入口不再重复；检查新按钮坐标不覆盖现有按钮。
3. 按 `npk-map.json` 检查每个自定义 ImagePack 可解析，引用帧号小于实际帧数；原生 HUD 贴图继续由原包提供。
4. 保存候选后重新从 PVF 导出上述文件，比对内容；记录候选 PVF 完整 SHA256，不用“工具保存成功”代替业务键回读。
5. 实机检查红X/透明/重复底板、点击区域、ESC、分辨率、选角与城镇；修改当前候选后重新验证，不能沿用旧包验收。
