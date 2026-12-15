# 成品服被动抓包工作包

本目录是「真实客户端 + 回环被动抓包」方案的完整工具和说明。目标是把成品服的合法请求、回包、opcode 和字段形状记录下来，回填 `Scan/feature-ledger-2026-12-15.csv`，给 S9A1 服务端对齐协议使用。

> 被动抓包只监听本机回环网卡，不修改客户端、不改绑定、不向成品服发送伪造请求。原始抓包、玩家库、dump、日志、密钥都只留在本机，不要提交到 Git。

## 1. 目录

```text
Scan/
├── feature-ledger-2026-12-15.csv   # 功能总账（唯一状态来源）
├── shards/                         # 当前分片
├── tasks/                          # 分片任务说明
├── reports/                        # 脱敏结果报告
└── passive/
    ├── README.md                   # 本文件
    ├── capture-checklist.md        # 单人功能抓包清单
    ├── start-capture.ps1           # 启动回环被动抓包
    ├── decode-capture.ps1          # 解码抓包为 jsonl
    └── tools/
        ├── loopback_sniff.py       # 被动抓包脚本（需管理员）
        ├── capdec/                 # 明文十六进制解码器源码
        ├── capjson/                # 时间线 jsonl 解码器源码
        ├── probe100/               # relay 主动探针源码（辅助构造/验证请求）
        └── prebuilt/               # 已编译好的 Windows 成品（直接运行）
            ├── capdec/
            ├── capjson/
            └── probe100/
```

## 2. 环境要求

- Windows 10/11 x64
- 管理员权限的 PowerShell（`loopback_sniff.py` 使用原始套接字 `SIO_RCVALL`）
- Python 3.10+（抓包脚本只用标准库）
- .NET 10 运行时（运行 `prebuilt` 里的解码/探针成品；如果自己重新编译，需要 .NET 10 SDK）
- 已能启动成品服（100cn）和 DNF100 37.9.13 真实客户端

`prebuilt/` 已包含本次构建的 exe、dll 和运行时配置，拉取分支后不需要先编译即可抓包和解码。

## 3. 拉取

```powershell
git clone -b scan/passive-capture-20261216 https://gitee.com/nnlt/dof100service.git
cd dof100service
```

已有仓库时：

```powershell
git fetch origin scan/passive-capture-20261216
git switch -c scan/passive-capture-20261216 origin/scan/passive-capture-20261216
```

## 4. 开始抓包（关键：先开抓包，再连客户端）

1. 启动成品服和登录器，但**先不要点登录器【开始游戏】**。
2. 打开管理员 PowerShell，在仓库根目录执行：

```powershell
powershell -ExecutionPolicy Bypass -File .\Scan\passive\start-capture.ps1
```

脚本会创建 `Scan\passive\captures\passive-<时间戳>\`，默认监听：

- hosts：`127.0.0.2,127.0.1.9,127.0.1.33`
- ports：`7001,10018,10019`
- `7000` 端口的载荷只记录长度（避免把登录口令写入抓包）

3. 保持抓包窗口不关闭，再点【开始游戏】、登录、进入角色并操作功能。
4. 结束抓包：在抓包目录创建 `STOP` 文件，或按 `Ctrl+C`：

```powershell
New-Item -ItemType File .\Scan\passive\captures\passive-<时间戳>\STOP
```

> 必须在客户端启动/连接前开抓；中途开抓时密钥可能已经错过，看到的 body 仍可能是密文，不能据此判断服务端加密。每次换功能前建议先在聊天框输入 `#编号` 方便切分时间线。

## 5. 解码与查看

对抓包目录里的游戏连接 `.bin`（例如 `conn-00003-10019.bin`）解码：

```powershell
powershell -ExecutionPolicy Bypass -File .\Scan\passive\decode-capture.ps1 `
  -Capture .\Scan\passive\captures\passive-<时间戳>\conn-00003-10019.bin
```

生成同名 `.jsonl`，每行一帧，字段：

- `dir`：`c2s` 或 `s2c`
- `cls` / `op`：协议类和 opcode
- `len` / `plainLen` / `wireBodyLen`：长度
- `hex`：明文 body（0/1 握手材料永远为空）
- `raw`：原始帧

也可直接使用 `prebuilt\capdec\capdec.exe <conn.bin> [显示字节数] [op过滤]` 查看明文十六进制。

## 6. 记录结果

1. 只修改自己负责的 `Scan/shards/shard-XX.csv`，或把新功能写到 `Scan/reports/` / `Scan/new-features-inbox.csv`。
2. `证据` 列填本地抓包目录名或脱敏摘要，**不要**把 `.bin`、`.jsonl`、`.sqlite3`、dump 或日志提交到 Git。
3. `已抓成功opcode` 必须基于成功响应（例如首字节 `01` 或模块成功结构），错误码不算成功。
4. 提交前检查 `git status`，确认没有把抓包文件误加入暂存区。

详细认领、字段约定和 PR 流程见 `Scan/README.md`。

## 7. 重新编译工具

工具源码的 `Serve100.Protocol` 引用已改为仓库相对路径。在仓库根目录执行：

```powershell
dotnet build .\Scan\passive\tools\capdec\capdec.csproj -c Release -o .\Scan\passive\tools\prebuilt\capdec
dotnet build .\Scan\passive\tools\capjson\capjson.csproj -c Release -o .\Scan\passive\tools\prebuilt\capjson
dotnet build .\Scan\passive\tools\probe100\probe100.csproj -c Release -o .\Scan\passive\tools\prebuilt\probe100
```

`probe100` 用于 relay 主动探针/构造请求，是辅助手段；当前主路径仍是真实客户端 + 被动抓包。

## 8. 常见问题

- **抓包目录里没有 10019 连接**：确认客户端确实连到本机回环（`127.0.1.x`），并确认抓包在客户端连接前启动。
- **body 是密文/`decryptOk=false`**：通常是没有抓到 0/1 握手材料，或中途才开抓；重新按「先抓包、再开客户端」流程操作。
- **`UnauthorizedAccessException` 或原始套接字失败**：用管理员权限运行 PowerShell。
- **解码器找不到文件**：确认使用的是 `prebuilt\capjson\capjson.exe`，且 `.NET 10` 运行时已安装。
