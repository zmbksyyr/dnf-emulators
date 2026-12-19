# S9A1

## 文件位置

- 服务端源码：`Server/src/`；测试：`Server/tests/`
- 测试插件：`Plugins/QuickTest100/`
- 客户端工具：`ClientTools/`；启动器：`ClientTools/Launcher/`
- 控制台：`Console/`；脚本入口：`Tool/Commands/`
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
- 不要覆盖在线输出或玩家数据；部署前先备份。
- 账号、令牌和本机路径不要写进仓库。
