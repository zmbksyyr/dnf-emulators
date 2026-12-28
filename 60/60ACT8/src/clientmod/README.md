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
