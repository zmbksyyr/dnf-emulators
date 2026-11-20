# 精灵的诗歌

## 当前进度（2026-11-21）

- 登录、角色名单、建角、冒险团起名已通（真客户端实测）。
- 点“开始游戏”进城卡住的根因已找到并修好：subtype-0 漏写了角色名字段，客户端读错位导致城镇加载不完。修复已部署，等真机验证。
- 主线任务、技能、组队、掉落、深渊、团本、商城、强化、副职业、公会都已实现（多数是按协议设计，未经真机全验证）。
- 经验曲线 `Leveling.cs` 还是 n*100 占位公式，真机长时间玩之前必须用 PVF 经验表替换。

## 编译

前提：.NET 10 SDK。

```
dotnet build DnfServer.slnx -c Release
```

产物在 `src/DnfServer.Host/bin/Release/net10.0/DnfServer.Host.dll`。构建 0 错误是正常状态。

## 运行

在产物目录执行：

```
dotnet DnfServer.Host.dll --game-ip 127.0.0.1 --port 7001 --protocol s4 --s4-encrypt-replies
```

- `--s4-encrypt-replies` 必须带，真客户端不接受明文回包。
- 7001 是频道选择器；游戏服监听 20 个频道端口。
- 日志只写控制台，启动时重定向保存：`... > server.log 2>&1`。

## 数据库

`Data/dnf.db`，SQLite，相对启动时的工作目录（产物目录下就是 `Data\dnf.db`）。首次启动自动建库建表。

里面有账号（Mid 认人）、角色、时装、任务进度、冒险团名、背包。服务器运行时不要复制/移动它，不要删库。

## 结构

- `src/DnfServer.Host` — 入口、TCP 监听、路由。
- `src/DnfServer.Protocol` — 组帧、编解码、加密。
- `src/DnfServer.Game` — 纯游戏逻辑，不碰 Socket/SQL。
- `src/DnfServer.Infrastructure` — SQLite、配置、PVF 读取。

S4 加密：334B 会话密钥，算法按 `opcode % 14` 选（XTEA、CAST-128、RC6-byte、Twofish、AES-128、Skipjack、Blowfish、XOR、Noekeon、Anubis、Khazad、MULTI2）。
