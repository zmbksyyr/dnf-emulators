# S9A1

## 文件位置

- 服务端源码：`Server/src/`；测试：`Server/tests/`
- 测试插件：`Plugins/QuickTest100/`
- 客户端工具：`ClientTools/`；启动器：`ClientTools/Launcher/`
- 控制台和玩家登录器：`Console/`（共用一套源码，不要另起登录器目录）；脚本入口：`Tool/Commands/`
- 构建输出：`Server/artifacts/`；成品：`dist/`
- 使用与配置说明：`README.md`、`Docs/Setup.md`、`开始使用.md`
- 模块与协议事实：`Docs/Modules/`、`Docs/Protocols/`

## 推送到 Gitee

Gitee 仓库为 <https://gitee.com/nnlt/dof100service.git>，主分支 `main` 受保护。新任务从最新 `main` 建分支，已有任务直接推送对应分支。

- 用户要求推送 Gitee 时，直接用本机已配置的访问令牌和 Git 命令行推送任务分支。核对远端提交号后汇报分支和提交号，不在命令、日志或仓库中写入令牌明文。
- 默认不开网页、不创建 PR、不代为合并，合并由对方处理。“给那边合并”只表示把分支推给对方。只有用户明确要求某项操作时，才执行该项操作。

以下示例在已有任务分支上运行，远程名以本机 `git remote` 为准。

```powershell
git status --short
git remote
git fetch upstream --prune
$branch = git branch --show-current
git push -u upstream $branch
git rev-parse HEAD
git ls-remote upstream "refs/heads/$branch"
```

- 直接改最终路径下的文件，不用临时目录中转。`main` 前进后先合入再推送。
- 仅当用户明确要求创建 PR 时，在 PR 中写明改了什么、跑过哪些验证、哪些没验证。无冲突不等于审核通过。
- 默认由他人审查和测试。用户本人明确要求代为合并指定 PR 时，核对最新提交、完成代码审查和定向测试后，允许代理使用用户授权的 Gitee 账号通过 API 提交审查和测试结果，即使该账号也是作者。只对实际通过的项目标记通过，提交变更后重新核对。不得修改保护规则或强制合并。
- 多台电脑统一从 `main` 更新。先检查本机改动，切回 `main` 后运行 `git fetch <远程名> --prune` 和 `git merge --ff-only <远程名>/main`。合并 PR 时保留提交历史。用户要求清理分支时，只删除已被远端 `main` 完整包含且没有在用的分支。
- 不要 `--force` 推送。被拒绝时先 `fetch` 并查看与远端任务分支和 `<远程名>/main` 的差异。有分叉先处理，不要覆盖远端历史。

## 注意事项

- `Server/Data/Pvf/Script.pvf`、游戏客户端、玩家存档/数据库、原始抓包、`Work/`、本机配置、构建输出不提交；不要用 `git add -f` 绕过 `.gitignore`。
- 本项目开发、抓包、联调、测试和部署一律直接在原目录、原环境操作，包括参考成品服。不要备份，不要建隔离环境或副本。任务涉及的本地文件、程序、数据库、存档及测试数据均可按需直接修改、覆盖或删除。
- 所有本地存档都可直接增删查改。为验证当前任务，可对测试涉及的任何进程执行所需操作，包括结束正在运行的进程并重新启动，无需另行询问用户。
- 直接启动成品服务端时，同步更新 `dist/Console/server-mode.json` 的 `Pid` 和实际 `AccountMode`（本机 local 为 false），避免控制台误报模式不符。
- 账号、令牌和本机路径不要写进仓库。更新服务器地址、验签公钥、签名私钥和网盘凭据也不进仓库，只放本机的 `Console/update.local.props` 或仓库外。

## 进城与刷图的存档性能约定

- 进城按需加载见 `Docs/Modules/PixelAirship.md` 和 `Docs/Protocols/Guild.md`。公会小组列表走 C1774 动作 11。只在同连接已有 C143 排队时省略 C120 里的重复活动推送，短登录和换线不得等 C143。飞空艇进城登录计数保留，像素和飞空艇初始全表分批投影，提前操作必须读最新进度。回归用 `Native town bootstrap`、`EV601`、`EV2557`、`Guild small groups`、`FissureWatcher EV143`。客户端按同一角色、同起点和等长窗口采集 Present 帧间隔，单列首次有效输入，未观察到的可操作时刻不得用握手成功代替。
- 进城首人耗时按同一连接 C4 Received 至最后一次 LocalEntryTownReady 分段核对，另外报告开服到监听耗时。不得用活动读取微基准代替整段实测。保留 FoundationService 的称号簿、任务投影并行预热，公共任务索引只能按不可变资源版本复用，任务资格、心情、奖励和回执都按当前角色实时判定。
- 台湾版 FreshRoot 的 `CharStore.cs` 中 `SaveFile / ScheduleSaveLocked(120) / FlushPendingSave` 是本服刷图存档的参考。用户已接受硬崩溃回滚最后一批，明确要求 GM 优先。见 `GameSession.cs`、`LocalDungeonSaveWindow.cs` 和 `SqliteStateStore.DungeonSaves.cs`。同房击杀（本人或队友归属，含精英、首领、深渊、攻坚和清房）、升级、金币和普通装备拾取先按包序校验并更新内存，首次发布起 120 ms 合并保存，后续操作不得续期。禁止在窗口内占用数据库写锁、等待凑包或恢复逐怪提交。逐笔回执和版本必须与最终角色、背包和活动变化同事务落盘。
- 换房、通关、重放、GM 修改和其他非合批命令之前先刷完。同账号接管须等旧会话收尾。保留 owner、epoch、角色版本、账号版本、回执头和外部改档校验。冲突时终止旧会话，禁止换成新版本号后重写旧快照。不同账号独立准入，城镇和队伍广播按接收连接排队，世界锁内不得等慢连接。保持 N86 及 N28、N2、N29 顺序。
- 角色资产和防重留在玩家库。打怪、开盒、装备拾取流水分别使用同目录的 `.combat.db`、`.boxes.db`、`.pickups.db` 后缀，流水不得触发发奖。保留旧拾取历史的合并查询。活动查询见 `SqliteStateStore.ActivityReads.cs`，只复用校验过且数据库未变的账号快照，仍按需读活动文档、计算在线时长。
- 定向回归用 `Dungeon native batch`、`Local entry concurrent account admission`、`Party world slow peer`、`Party dungeon slow peer`、`GM pickup hot store`、`Box event records only committed`、`Pooled activity reads`。同一负载测 `Native town activity reads`、`Dungeon OpenPlayers rich workload`、`Dungeon OpenPlayers mixed pickup`，必须单列连杀后首件装备延迟和存档冷读结果。

## 任务系统开发规范

1. **使用台湾版底座。** 从同步盘「源码参考」的 `DNF100CN-Perfect/02-开发源码/精灵的诗歌/src/FreshRoot` 追实际入口和运行时加载的表。目录、父子步、选图、目标、剧情终点、结算与解锁的调用关系见 [QuestExecution](Docs/Modules/QuestExecution.md)。交叉核对典藏 1.2、精灵 `poemtry-of-elves`、115 自修版及目录内源码 ZIP。记录本机 100 版 PVF 和协议与参考实现的差异。
2. **先找到第一处未发生或提前发生的事件。** 按同一角色、局、房、层和封包顺序追接取、入图、加载、演员退场或 NPC 回调、目标、结算、交付、后继。区分 N561 目标就绪、N31 通关、C34 交付和后继可接。禁止把提示框、电影结束回报、超时或手册亮起当成完成证据。
3. **一次覆盖同一机制。** 先用 `Tool/Measure-QuestTriggers.ps1` 按触发形态归组，追查同类任务和现存特判。台湾版路线和阵营表由 `py -3 Tool/Import-StoryRoutes.py <FreshRoot目录>` 整批生成，禁止手改生成表。按本版 QST、DGN、MAP、ACT、CMT 校验任务连接、真实生成位、阵营、切层与触发顺序。共用判定放在目录或执行器，复用 `LocalQuestRoute`、`LocalQuestHuntTarget` 与 `LocalDungeonCinematicBindings`。删除被替代的旧分支，禁止继续按 ID、章节或等级段叠补丁。确有独立脚本行为时，记录参考源码和本版证据，限定适用条件并写反例。
4. **验证真实推进。** 选报障链和其他章节的同类任务，覆盖过早、错图或错对象、缺条件、重复回调和正常后继。核对奖励与持久化只发生一次。对照变更前后的资源分组结果，按机制运行定向用例。缺失资源、未支持分类、静态命中、服务端回放通过、客户端实测分开报告。不得把目录可解析计作可通关，不得靠改存档或发奖让验证通过。

## 效率红线（用户明确要求）

- 源码参考铁律。修复或补齐服务端功能优先查同步盘「源码参考」中的源码。任务系统按上节执行，同类任务的资源检查和共用路径重构属于一次修复的范围。交接注明参考版本、源码位置和验证结果。
- Debug 联调铁律：每次修复完成后，主动用 DNF 控制台结束旧游戏进程。更新服务端并确认就绪后，立即通过控制台自动拉起游戏，核实新客户端已接入本次服务端，尽量进入当前测试角色的城镇再交付。不要停在服务端启动成功，也不要等用户自己点“进游戏”。如果用户已经通过控制台重新拉起并连上本次服务端，保留这次新会话。
- 严禁防御性编程：按实际问题直接修复，不为假设情况加判断、兜底、重试或回退。
- 严禁备份：都是测试环境，改代码、改数据、部署都不复制存档、旧程序或配置，也不在脚本里夹带备份步骤。
- 动手前先读本文件。
- 先按用户原话做最小闭环，不自行扩张成大规模排查、全量审计或长时间研究；需要猜意图时先问一句或按最直接的方案实现。
- 单次验证先用编译、定向用例和实际接口冒烟，禁止动辄跑全量测试/多组回归拖几十分钟；除非用户明确要求全量验证。
- 部署后只核对直接影响本次需求的接口和文件，核对完立即汇报；不要反复确认已经通过的项。
- 同类问题拖到三分钟以上仍未交付时，必须停止扩展范围，先交付可用版本并明确剩余边界；禁止把三分钟能做完的事拖成十分钟以上。
- 不要追查、迁怒或处罚其他智能体；耗时过长由当前执行者负责收敛并改进流程。
