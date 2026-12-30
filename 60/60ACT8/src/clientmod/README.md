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


## d3d8 窗口化代理（`d3d8_window.c`）

`d3d8.dll` 是 x86 窗口化代理（转发到系统 `SysWOW64\d3d8.dll`），hook `Direct3DCreate8` → device vtable[15] `CreateDevice` / vtable[14] `Reset`，把原版客户端的全屏 640×480 呈现参数改为窗口化，并写入 `Client\wbds_guard.log`。

**2026-12-30 修复（PR #12）**：窗口显示做回原版原始分辨率，窗口不再自行拉伸：

- 窗口样式由可缩放/可最大化的 `WS_OVERLAPPEDWINDOW` 改为固定尺寸样式 `WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX`（去掉 `WS_THICKFRAME` 与 `WS_MAXIMIZEBOX`），拖拽边框、双击标题栏、Aero Snap 都无法改变窗口大小；
- 客户区严格保持客户端原生 640×480（`AdjustWindowRect` 按固定样式反算外框尺寸，Reset 后重新套用）；
- 进程入口启用 DPI 感知（Win10 1703+ 用 `SetProcessDpiAwarenessContext(PER_MONITOR_AWARE_V2)`，旧系统回退 `SetProcessDPIAware`），避免 125%/150% 显示缩放把 640×480 窗口按位图拉大；
- 仍保留原多开定位行为（窗口停靠主屏右下角），方便同机多开/自动化。

构建（MinGW-w64 i686 GCC）：

```bat
i686-w64-mingw32-gcc -shared -O2 -o d3d8.dll d3d8_window.c d3d8.def -static-libgcc -Wl,--enable-stdcall-fixup
```

产物 `d3d8.dll`（约 52 KB）部署位置：`Client\d3d8.dll`（V 与 V1.0 两版发布包均含）、`releases/V/Client补丁/d3d8.dll`、`releases/V1.0/Client补丁/d3d8.dll`。
