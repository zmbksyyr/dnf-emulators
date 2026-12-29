# DNF115CN 56.5.15.0 · Go 服务端 + Go 登录器（开源版）

> 面向 56.5.15.0 客户端的自研 **Go 服务端** 与 **Go 登录器（v3）** 源材料，供学习、研究与二次开发。
> 不是官方程序；不含客户端本体、不含 PVF、不含官方素材。请自备客户端。

---

## 一、这个仓库是什么

- `server/` —— Go 服务端源码（模块名 `dnflocal`，主程序 `cmd/channelprobe`）。基于对 56.5.15.0 客户端协议与社区恢复版 C# 蓝本的研究，把登录、选角、入城、外观、背包、装备成长等模块一项项接线跑通。
- `launcher/` —— 自研 Go 登录器 v3 源码（`cmd/launcher` + `internal/`），Win32 GUI，一键起服 + 起客户端、状态显示、诊断包、崩溃日志。
- `docs/` —— 规格、模块清单、各阶段改动报告与实机验证记录、回填报告、反汇编摘录。
- `client-patch/` —— 客户端小补丁：`dstr.dat`（保护券生效提示文案修复）。
- `tools/` —— 小工具：`pvf_read.py`（只读的 Script.pvf 解析/提取脚本）。

## 二、当前进度（截至 2026-12-26，整理时的快照）

**已实机验证通过：**

| 模块 | 内容 |
|---|---|
| 基础 | 登录 / 选角 / 入城、普通频道列表与切换、外观与换装（actor_basic565 / actor_detail / NOTI14 / NOTI13） |
| 装备穿戴 | 太初武器等 PVF 装备模板回退查找后正常穿戴 |
| 结束游戏 | op3 退出流程 16B 应答、客户端正常断开（exit_code 0） |
| 剧情重播 | 选角快照补齐 StoryDigest / UiGuide / Synopsis，重登不再重播 |
| 教程标记 | op143 回 ack，完成标志 0..77 并入存档 flags |
| op205 增幅书 | 投资消耗与写回 |
| op430 锻造 | 固定锻造券、炉岩核随机锻造、便携锻造、等级写回与重登持久化 |
| op80 强化/增幅 | 2A 固定/便携券/旧保护券；2B NPC 付费（金币 + 3037/3242，按表行数量扣）；Safe 安全强化；失败降级；保护券生效（到保底、耗一张、不碎）；无保护碎装（无色小晶块 + 强烈之痕迹/浓缩的纯洁之骸，落材料页）；成功后逐槽刷新可连续点 |
| op80 2C 升率药水 | 44 号使用 → 生效计时/冷却 → 通知 257 → 便携/付费掷骰加成功率（固定券与 Safe 不吃）。已实现、单测通过，实机尚未单独记录使用 |
| 客户端文案 | `dstr.dat` 字符串 35068 由占位 `dnf_35068` 改为「保护券已被消耗」 |

**已交付、未实机复测（hotfix-i，阶段 7b 纠偏）：**

- `op2135 装备升级`（`Cn115EquipmentUpgradeHandler`）：hotfix-h 初版实机升级成功且重登仍在，但被判定“材料/逻辑不对”。hotfix-i 纠偏已完成并单测通过（`docs/规格-阶段7b-op2135纠偏.md`、`docs/阶段7b-op2135纠偏改动报告.txt`）：
  - 费用数值复核无误：Mode1 金绿柱石(10327283)×300 + 金币 200,000；Mode2 传说灵魂(10361514)×1、无金币。
  - 修正逻辑：Mode2 武器不再套用选项等级门槛（`401040140`、`117040127` 等可直接升）；领域之主防具才校验四属性等级 ≥80，且成功后清空 `state[154:175]` 并删除 `item_random_options` 行（官方“移除 1~4 属性”）。
  - **实机状态：hotfix-i 能正常起服进游戏（launcher-events 见 hotfix-i server_ready、客户端 exit 0），但 events 里没有任何 op2135 请求——升级逻辑与材料扣取未经实机复测。**
- 未闭合：`10361514` 在蓝本里属账号共享材料（官方有“取用金库材料”），目前仍从角色背包扣；账号 40 次限额与 `command2640` 未做；`AccountLimit` / `Limited` 只解析未执行。

**待做（按 `docs/模块接线总清单-20261225.md` 编号，`docs/模块细分-待挑选-20261226.txt` 有 140 个小项可认领）：**

任务链路（22）、教程/剧情后续（23）、进图/结算（24）—— 计划随主线任务推进时一起修；
装备线其余：op272 附魔宝珠（6）、装备觉醒（7）、继承（8）、修理（9）、分解/制作/提取（10）、徽章/宝石（11）、魔法封印（12）、附魔与制作专业（13）、装扮（14）、宠物（15）；
消耗品/移动/排序（16）、随机盒/礼包（17）、商店（18）、邮件/仓库（19）、角色创建（20）、技能（21）、系统杂项（25）。
团本/军团/组队暂不做。

## 三、目录结构与占位符

```
.
├─ server/         Go 服务端（cmd/ internal/ configs/ go.mod go.sum）
├─ launcher/       Go 登录器（cmd/launcher internal/ scripts/ proxydll/ configs/*.example ...）
├─ docs/           规格、报告、清单、反汇编摘录、回填报告
├─ client-patch/   dstr.dat 修复版 + 说明.txt
├─ tools/          pvf_read.py
├─ README.md  LICENSE  CONTRIBUTING.md  CHANGELOG.md  .gitignore
```

文档与脚本里用占位符代替了维护者本机的路径：

| 占位 | 含义 |
|---|---|
| `[workspace]` | 维护者本地工作目录（已脱敏） |
| `[客户端目录]` | 56.5.15.0 客户端根目录（含 `DNF.exe`、`Script.pvf`） |
| `[临时目录]` / `[用户目录]` | 本机临时目录 / 用户配置目录 |
| `[VS2022]` | Visual Studio 2022 构建工具目录 |

另：`server/` 里有两个测试文件里的 `E:/tmp/x`、`E:/tmp/nudpdiag-test` 是**合成测试字面量**（仅用于测试参数解析），不是真实路径。

## 四、怎么编

环境：Windows 10/11 x64，Go 1.26.5（`go.mod` 声明 `go 1.26`），纯 Go 标准库，`CGO_ENABLED=0`。

**服务端**（在 `server/` 目录下）：

```powershell
go build -trimpath -o bin\channelprobe.exe .\cmd\channelprobe
```

> 运行需要 `Script.pvf` / `Script.inner.pvf` 与由它生成的一批目录 JSON（`catalog`：`starter.json`、`gameplay.json`、`world.json`、`quests.json` 等 12 份）。这些是由 PVF 解析生成的数据文件，**未随本仓库提供**；`server/configs/` 下另有 4 份运行期配置（`channel.json`、`characters.json`、`initial-hotbar.json`、`local-wallet.json`）。

**登录器**（在 `launcher/` 目录下）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1
# 默认用 PATH 里的 go；也可 -GoExe <完整路径>；产物在 bin\dnf-launcher-v0.exe 与 -console.exe
```

- 运行前把 `configs\launcher.json.example` 复制成 `configs\launcher.json`，把里面的路径改成你的实际路径：
  - `server.exePath`（你编出的服务端 exe，示例写的是 `..\..\server\bin\channelprobe.exe`）、`server.cwd`（示例 `..\..\server`）
  - `server.args` 里 `catalogs\*.json` 指向你的 catalog 目录；`-pvf-path` 指向你的 `Script.pvf`
  - `server.expectedExeSize`/`expectedExeSha256` 示例留空/0（不钉死哈希；想钉就填你自己 exe 的大小与 SHA-256）
  - `server.channelConfigSource` 指向 `..\..\server\configs\channel.json`（已随仓库）；`server.scriptFixtureSource` 指向 `..\fixtures\script-v5-17gid-cn.bin`（**已随仓库提供**，在 `launcher\fixtures\`）
  - `server.seedDatabaseFrom` 示例为空
- `configs\account.json.example`、`configs\login-info.json.example`：复制为 `account.json`、`login-info.json` 使用；不保存密码。
- `scripts\prepare-client-copy.ps1` 需要一个客户端目录作参数（`-Source <你的客户端目录>`），会在 `launcher\client-copy` 生成副本、给 5 个大目录建 junction、并换上代理 DLL。
- `scripts\server-launch-args-template.txt` 是开发期调试模板，里面 `catalogs/…`、`fixtures/…`、`runs/…` 都是相对示例路径，按需修改；`start-server-v0.ps1` 现在需要显式传入 `-ServerExe`、`-ServerCwd`。
- `proxydll\build-proxy.ps1` 需要设置环境变量 `VCVARS64`（vcvars64.bat 路径）或用 `-VcVars` 指定；`proxydll\bin` 编译产物未随仓库提供。

## 五、客户端与补丁

**客户端本体（太初之路 56.5.15.0，约 60 GB）**

- 夸克：https://pan.quark.cn/s/dbd99cad45ce?pwd=7ZM8
- 百度：https://pan.baidu.com/s/16Jd-HI2XqQxdXhTMOh8V7g?pwd=urvv

**客户端逆向资料（IDA 数据库 + 报告与证据，约 10.45 GB）**

- 夸克：https://pan.quark.cn/s/dc4086128b1e?pwd=KrHd
- 百度：https://pan.baidu.com/s/1qXyH_86WbsF68FmAvwi5Fg?pwd=kypd

（提取码已带在链接的 `?pwd=` 里；夸克 / 百度任选其一即可，网盘资料随时可能失效。补丁 `dstr.dat` 已含在下面的 `client-patch` 里，下完客户端覆盖同名文件即可。）

- 客户端补丁：`client-patch\dstr.dat`，直接覆盖客户端根目录同名文件即可（原版 1,980,924 字节 `3595255b…` → 修复版 1,980,936 字节 `081abc2b…`，唯一改动为字符串 35068「保护券已被消耗」）。详见 `client-patch\说明.txt`。

## 六、测试与已知问题

- 定向单测（如 `go test ./internal/catalog ./internal/characters ./cmd/channelprobe`）在提供 `DNF_AMPLIFY_PVF`（PVF 路径）等条件下可通过；`internal/catalog/ordinary_sources_test.go` 已改为读环境变量 `DNF_AMPLIFY_PVF`，未设置时自动跳过。
- **全量 `go test ./...` 会有若干包失败**：一类是仓库缺少相对路径夹具（`data/catalog/*.json`、`data/client-560/...` 等），一类是 Windows 下临时目录清理报 `unlinkat … The directory is not empty.`（测试全部 PASS 后工具清理阶段才报）。这些是已知环境类失败，不代表新改动坏了。
- `go vet ./...` 有一条既有告警：`internal/catalog/amplify.go:269:9: return copies lock value … contains sync.Mutex`（`go vet -copylocks=false ./...` 通过）。
- 未做：任务链路/进图结算、op2135 实机复测（hotfix-i 纠偏已交付、未实测）、大量清单模块（见上）、团本。
- 未尽事项：登录器 `launcher/README.md` 里仍保留部分开发期历史描述与旧配置片段（路径已脱敏）；文档中提到的本地目录（`.handoff`、`HANDOFF`、`tools`、`fixtures` 等）属于维护者的工作目录，未随仓库提供。

## 七、许可与参与

- 许可证：**GNU Affero General Public License v3.0（AGPL-3.0）**，全文见 `LICENSE`。
- 欢迎修 bug、补模块、补文档：怎么交、认领规矩见 `CONTRIBUTING.md`（在 GitHub 上 `Issues → New issue` 可用「认领模块」模板按编号认领）；`docs/修复记录.md` 记录了各阶段修过什么、为什么。
- 提交规矩（只收源码、不收二进制、不新增外部依赖）与审 PR 要点见 `CONTRIBUTING.md` 与 `SECURITY.md`。
- 免责：仅供学习研究；请勿用于商业运营或侵犯他人权益。客户端、PVF 及其中素材版权归原权利人所有，本仓库不包含它们。

## 八、致谢与参考

- 社区恢复版 C# 蓝本（业务语义参考；具体到哪个文件、哪一行，见 `docs/` 各规格里的引用）。
- Gitee 公开项目 115cn-public（仅作设计与资料参考，未随仓库分发）。
- 所有参与实测、提 bug、修模块的人。
