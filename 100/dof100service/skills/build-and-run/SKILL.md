---
name: build-and-run
description: 编译、启动、停止 S9A1 服务端与客户端，并运行受影响的测试。用户要求"编译""启动服务端""进游戏""跑测试"时使用。
---

# 编译与运行

## 日常入口（仓库根目录）

| 入口 | 作用 |
| --- | --- |
| `一键启动.bat [-ClientDirectory "<客户端目录>"]` | 关闭旧会话 → 按需编译 → 打开登录器 |
| `编译并启动.bat` | 强制编译登录器与配套工具，不跑测试 |
| `一键关闭.bat` | 按归属关闭登录器、客户端、服务端、抓包窗口 |
| `工具菜单.bat` | 配置、测试、日志、抓包、资源检查 |

## 开发者命令

```powershell
.\Tool\Commands\BUILD.bat          # 编译服务端，输出 Server/artifacts
.\Tool\Commands\START_SERVER.bat   # 仅启动服务端
.\Tool\Commands\STOP_SERVER.bat
.\Tool\Commands\TEST.bat --group <组>        # 受影响回归
.\Tool\Commands\TEST.bat --case '<用例子串>'
.\Tool\Commands\CHECK.bat          # 静态检查 + smoke（需要 Python 3）
```

直接调用：

```powershell
powershell -File Server\BUILD.ps1 -Root <Server 的绝对路径>   # 必须传绝对路径
dotnet Server\artifacts\bin\Serve100.Host\release\Serve100.Host.dll --root Server
```

## 步骤

1. 编译后等待 stdout 出现 `FoundationReady` 再启动客户端（端口：频道 7001，游戏 10019）。
2. 并排测试副本可用环境变量改端口：`SERVE100_NEXT_Server__ChannelPort`、`SERVE100_NEXT_Server__GamePort`。
3. 停服务端：创建 `Server\runtime\stop.request`，或用 `一键关闭.bat`；不要按进程名全局结束。
4. 只跑受影响的用例；完整 basic/full 仅在确有需要时执行。纯文档改动不编译、不重启。

参考：[README](../../README.md)、[开始使用](../../开始使用.md)、[Setup](../../Docs/Setup.md)、[Testing](../../Docs/Testing.md)。
