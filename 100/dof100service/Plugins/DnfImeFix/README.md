# DnfImeFix（成品服 IME 模块独立复刻）

从成品服 `DNF100CN.ClientEnhancement.dll`（1.20 / 客户端 37.9.13.0）`.text` 里提取并复刻的输入法修复：
`[IME] installed 37.9 IME composition cancel guard + end-composition stale candidate cleanup (2 E8 call sites, 0 detours)`。

## 做什么

1. `DNF.exe+0x514B2B5`（`call ImmNotifyIME`）→ `ImeNotifyGuard`：`ImmNotifyIME(himc, 0x15 NI_COMPOSITIONSTR, 4 CPS_CANCEL, 0)` 直接返回 `TRUE`，游戏不再取消正在输入的组字；其他调用原样转发。
2. `DNF.exe+0x514B061`（`call memset`，WM_IME_ENDCOMPOSITION 清组字缓冲）→ `HookEndCompositionClearCompBuf`：先跑原 `memset`，再 SEH 保护地清理残留候选（`DNF+0xA0C6BF8` 组合串、`+0xA0C6B70=-1`、`+0xA8697D4=0`、`+0xA8697E0` 0x11000 字节清零）。
3. 清理抛异常时熔断（`disabled=1`），守卫回退原生行为，本次会话不再吞 `CPS_CANCEL`。

两处 `E8` 通过 `DNF.exe` 基址附近的 4 KB 跳板页（`FF 25 00000000 <abs64>` 两槽）间接跳转，和成品一致。

## 构建

```powershell
cmd /c "cd /d D:\BaiduNetdiskDownload\100banben\S9A1\Plugins\DnfImeFix && BUILD.bat"
```

产物 `out\DnfImeFix.dll`（MSVC x64，`/LD /O2 /EHa`）。

## 装载

- `DllMain` 只在宿主为 `DNF.exe` 时启动引导线程：等 `.text` 解密（约 8 秒）→ 5 处签名校验 → 分配跳板 → 改两处 E8 → 写 `DnfImeFix.log` 与 `<DNF目录>\dnfimefix-ready-<pid>.log`。
- 可被启动器 `DebugPlugin` 的 `WH_GETMESSAGE` 方式装入（导出 `DnfDebugGetMsgHook`），或任意注入方式加载。
- 与成品 `ClientEnhancement.dll` 同时存在时，成品先改了两处 `E8`，本 DLL 会记录 `call sites already redirected by another module ... skip` 并跳过，不覆盖。

## 导出

| 导出 | 说明 |
| --- | --- |
| `DnfImeFix_Install()` | 宿主为 DNF.exe 时安装，返回 1 成功 / 0 校验失败或被别的模块改过 / -1 跳板失败 / 2 已安装 |
| `DnfImeFix_InstallAt(base)` | 对指定基址安装（测试用） |
| `DnfImeFix_Uninstall()` | 两处 `E8` rel32 还原为原始值 `0x0133D740` / `0x0135873A` |
| `DnfImeFix_GetStatus(out)` | `{installed, disabled, sehLogged, swallowedCount, staleCleanupCount, dnfBase, trampoline}` |
| `DnfImeFix_Guard(himc, action, index, value)` | 守卫本体（测试入口） |
| `DnfImeFix_EndComposition(buf, fill, size)` | 结束组字包装本体（测试入口） |
| `DnfDebugGetMsgHook` | 启动器 `DebugPlugin` 需要的钩子导出 |

## 验证

`_work\ime-extract-20261225\test_dnfimefix.py`：静态比对 5 处签名 + 假 DNF 镜像上的安装/守卫/清理/SEH 熔断/卸载，全部通过。详见 `_work\ime-extract-20261225\成品服IME模块-逆向分析.md`。

## 边界

只对 DNF.exe 37.9.13.0（SHA256 `F8AAF5D9…BE60`）有效；签名不符会拒绝安装。未在受 ACE 保护的真实 DNF 进程内实测本 DLL。
