# 仓库与远程上传

当前主仓库为 `S9A1`，主分支为 `main`。服务端位于 `Server/`，启动器与资源兼容工具位于 `ClientTools/Launcher/`、`ClientTools/ResourceCompatibility/`，客户端测试插件位于 `Plugins/QuickTest100/`，随同一个 Git 仓库管理。

`origin` 地址：`https://codeberg.org/hongye/S9A1.git`。

## 提交范围

提交源码、测试、文档、配置示例、启动脚本、客户端工具和[资源清单](../Server/Data/resource-manifest.json)中 `IncludedInGit=true` 的三个精确文件：`Server/Data/channel_info.etc`、`Server/Data/Pvf/sk.dat`、`Server/Data/Pvf/Client100Profile.json`。保留 `.gitignore`、`.gitattributes`、`.forgejo` 等隐藏文件。

`Server/Data/Pvf/Script.pvf` 保留为本地只读输入，不提交、不随Git源码包导出；禁止 `git add -f` 或修改忽略规则重新跟踪。清单仍记录其运行所需大小和SHA256。全新检出需要自行提供匹配PVF，步骤见[Setup](Setup.md)。

编译输出、`Work/`、运行目录、玩家数据库、本机配置、原始抓包、dump、客户端和启动器二进制均不提交。不要直接压缩已运行的整个目录；需要源码包时按 Git 跟踪范围导出。

## 后续上传

以下为常规后续上传步骤，从 S9A1 根目录执行。先检查远程已有提交，保留历史，不强制推送：

```powershell
git status --short
git remote -v
git fetch origin
git log --oneline --left-right main...origin/main
git push -u origin main
```

远端有新增提交时先整合并验证；普通推送被拒绝时不要使用 `--force`。以上命令由维护者明确要求上传后执行。清除已上传PVF的历史属于维护者明确授权的单独仓库维护任务，不能由这组常规命令代替，也不能仅靠后续删除提交消除旧历史中的文件。

## 校验与导出

```powershell
python .\Tool\Check-PublicSource.py --root .
git diff --check
git fsck --full
git archive --format=zip --output="S9A1-source.zip" HEAD
```

`git archive` 包含已提交的服务端、启动器、资源兼容工具、插件及三个Git配套资源，不包含本地PVF或其他忽略文件。新下载后按[README](../README.md)提供匹配客户端与PVF，运行 `BUILD_CLIENT_TOOLS.bat -ClientDirectory '<客户端目录>'` 成对构建安装工具，然后启动；无需历史源码目录或预先取得启动器EXE。本地[PUBLISH程序包](Distribution.md)仍会校验并复制四个运行输入，其范围与Git源码包不同。完整测试要求见[Testing](Testing.md)。

顶层许可证待定；来源与授权范围见[LICENSE_STATUS](../LICENSE_STATUS.md)、[THIRD_PARTY_NOTICES](../THIRD_PARTY_NOTICES.md)和[BundledResources](BundledResources.md)。
