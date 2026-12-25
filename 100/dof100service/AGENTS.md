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

Gitee 仓库：<https://gitee.com/nnlt/dof100service.git>，本仓库远程名为 `upstream`，主分支为 `main`。

```powershell
git status --short
git remote -v
git fetch upstream
git log --oneline --left-right main...upstream/main
git push -u upstream main
```

不要 `--force` 推送。被拒绝时先 `fetch` 并查看 `main...upstream/main` 的差异；有分叉先处理，不要覆盖远端历史。

## 注意事项

- `Server/Data/Pvf/Script.pvf`、游戏客户端、玩家存档/数据库、原始抓包、`Work/`、本机配置、构建输出不提交；不要用 `git add -f` 绕过 `.gitignore`。
- 本项目的本地测试数据库可直接修改和验证。用户明确要求不做备份，部署时也不要额外复制存档或旧程序。
- 直接启动成品服务端时，同步更新 `dist/Console/server-mode.json` 的 `Pid` 和实际 `AccountMode`（本机 local 为 false），避免控制台误报模式不符。
- 账号、令牌和本机路径不要写进仓库。更新服务器地址、验签公钥、签名私钥和网盘凭据也不进仓库，只放本机的 `Console/update.local.props` 或仓库外。

## 效率红线（用户明确要求）

- Debug 联调铁律：每次修复完成后，主动用 DNF 控制台结束旧游戏进程。更新服务端并确认就绪后，立即通过控制台自动拉起游戏，核实新客户端已接入本次服务端，尽量进入当前测试角色的城镇再交付。不要停在服务端启动成功，也不要等用户自己点“进游戏”。如果用户已经通过控制台重新拉起并连上本次服务端，保留这次新会话。
- 严禁防御性编程：按实际问题直接修复，不为假设情况加判断、兜底、重试或回退。
- 严禁备份：都是测试环境，改代码、改数据、部署都不复制存档、旧程序或配置，也不在脚本里夹带备份步骤。
- 动手前先读本文件。
- 先按用户原话做最小闭环，不自行扩张成大规模排查、全量审计或长时间研究；需要猜意图时先问一句或按最直接的方案实现。
- 单次验证先用编译、定向用例和实际接口冒烟，禁止动辄跑全量测试/多组回归拖几十分钟；除非用户明确要求全量验证。
- 部署后只核对直接影响本次需求的接口和文件，核对完立即汇报；不要反复确认已经通过的项。
- 同类问题拖到三分钟以上仍未交付时，必须停止扩展范围，先交付可用版本并明确剩余边界；禁止把三分钟能做完的事拖成十分钟以上。
- 不要追查、迁怒或处罚其他智能体；耗时过长由当前执行者负责收敛并改进流程。
