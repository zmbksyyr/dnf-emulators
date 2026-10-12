# 仓库与远程上传

当前主仓库为 `S9A1`，主分支为 `main`。服务端位于 `Server/`，客户端测试插件位于 `Plugins/QuickTest100/`，两者随同一个 Git 仓库管理。

`origin` 地址：`https://codeberg.org/hongye/Server100.git`。

## 提交范围

提交源码、测试、文档、配置示例、启动脚本、客户端工具和[资源清单](../Server/Data/resource-manifest.json)指定的四个文件。保留 `.gitignore`、`.gitattributes`、`.forgejo` 等隐藏文件。

编译输出、`Work/`、运行目录、玩家数据库、本机配置、原始抓包、dump、客户端和启动器二进制均不提交。不要直接压缩已运行的整个目录；需要源码包时按 Git 跟踪范围导出。

## 后续上传

从 S9A1 根目录执行。首次上传前检查远程已有提交，保留历史，不强制推送：

```powershell
git status --short
git remote -v
git fetch origin
git log --oneline --left-right main...origin/main
git push -u origin main
```

远端有新增提交时先整合并验证；推送被拒绝时不要使用 `--force`。以上命令由维护者明确要求上传后执行。

## 校验与导出

```powershell
python .\Tool\Check-PublicSource.py --root .
git diff --check
git fsck --full
git archive --format=zip --output="S9A1-source.zip" HEAD
```

`git archive` 包含已提交的服务端、插件及配套资源，不包含忽略的本机文件。新检出后的构建与启动见[README](../README.md)，完整测试要求见[Testing](Testing.md)。

顶层许可证待定；来源与授权范围见[LICENSE_STATUS](../LICENSE_STATUS.md)、[THIRD_PARTY_NOTICES](../THIRD_PARTY_NOTICES.md)和[BundledResources](BundledResources.md)。
