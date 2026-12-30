# clientmod — 105度游戏管家内辅（V1.0）

`act8qol.c` 是 V1.0 客户端内辅（105度游戏管家 / QoL）源码：`~` 键面板、图鉴、深渊燃魂、MOD 开关（`modhide` 选图节点显隐）等；由 `version.dll` 自动加载进 `DNF.exe`（32 位进程）。V 版不含本内辅。

## 构建

用 MinGW-w64 **i686** GCC（本机位于 `D:\mingw32\bin\i686-w64-mingw32-gcc.exe`）：

```bat
build.cmd
```

等价命令：

```bat
i686-w64-mingw32-gcc -shared -O2 -finput-charset=UTF-8 -fexec-charset=GBK ^
  -o act8qol.dll act8qol.c -luser32 -lgdi32 -lws2_32 -lmsimg32 -static-libgcc
```

产物 `act8qol.dll`（约 319 KB）部署位置：

- `Client\act8qol.dll`（运行时实际加载，与 `qol.ini`、`qol_db.txt`、`qol_bg.bmp`、`qol_abyss.bmp`、`evt_art\` 同目录）
- `105度游戏管家\act8qol.dll`（分发副本）

## 2026-12-28 修复（s333）

`modhide_scan_once` 原先用 `VirtualQuery` 判断可读后直接解引用堆内存；与 DNF 主线程 `malloc/free` 抢跑时会访问已释放页，导致客户端随机闪退。现改为：

- `ReadProcessMemory` 按 1 MiB 分块拷贝到本地缓冲（相邻块重叠 0xd8 字节），只在缓冲上做模式匹配；
- 命中后用 `WriteProcessMemory` 写回并检查返回值，不再裸解引用目标进程内存；
- 10 个 MOD 开关默认仍全部关闭（保持原版隐藏副本行为），开关语义不变。


## d3d8 透传代理（`d3d8_passthrough.c`）

`d3d8.dll` 是 x86 透明转发代理：5 个导出函数直接 jmp 到系统 `SysWOW64\d3d8.dll`，**不做任何 D3D hook、不改写 `D3DPRESENT_PARAMETERS`、不修改窗口样式、不写 `wbds_guard.log`**。

**2026-12-30 还原（PR #13）**：PR #12 及更早的代理在 `CreateDevice` / `Reset` 中无条件把 `Windowed` 改成 `TRUE`，并给窗口强加 `WS_CAPTION` 标题栏，导致：

- 游戏设置里选「全屏」后触发的 `Reset(Windowed=0)` 被改回窗口化，始终进不了全屏；
- 窗口顶部出现原版没有的白色 Windows 标题栏条纹（含最大化按钮），且游戏后续重设样式还可能把窗口重新变成可拉伸。

现改回纯透传后，游戏内「全屏 / 窗口」完全按原版 `DNF.exe` 行为生效：全屏即 640×480 无边框独占全屏（无白条、不可拉伸），窗口模式也不再被 DLL 强加标题栏样式。进程入口仍启用 DPI 感知（Win10 1703+ `PER_MONITOR_AWARE_V2`，旧系统回退 `SetProcessDPIAware`），避免 Windows 125%/150% 显示缩放把 640×480 画面按位图拉大；该设置不创建也不改动任何窗口。

构建（MinGW-w64 i686 GCC）：

```bat
i686-w64-mingw32-gcc -shared -O2 -o d3d8.dll d3d8_passthrough.c d3d8.def -static-libgcc -Wl,--enable-stdcall-fixup
```

产物 `d3d8.dll`（44,738 B，sha256 `8b6b1c276b816b91ac516dedb505287d8c336f806e21edf0c4595cb6715e8d0a`）部署位置：`Client\d3d8.dll`（V 与 V1.0 两版发布包均含）、`releases/V/Client补丁/d3d8.dll`、`releases/V1.0/Client补丁/d3d8.dll`。
