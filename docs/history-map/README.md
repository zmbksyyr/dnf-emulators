# 上游历史 SHA 对照表（history-map）

本目录记录每个上游仓库经 `git filter-repo` 重写、合并进本仓库 `main` 后的新旧提交 SHA 对照，用于历史追溯。之所以需要对照表，是因为把上游历史重写进子目录会改变每一个提交的 SHA。

## 文件说明

- 文件名：`<等级>__<上游目录名>.tsv`，例如 `95__95JP-Store.tsv`，与 `main` 中的 `95/95JP-Store/` 目录一一对应。
- 每个文件头部用 `#` 注释记录了上游地址、目标子目录与所用的 filter-repo 命令。
- 数据为两列，以空格分隔：

  | 列 | 含义 |
  |---|---|
  | `old` | 上游仓库的原始 commit SHA |
  | `new` | 重写进 `<等级>/<目录>/` 后、实际存在于本仓库 `main` 历史中的 commit SHA |

- `new` 为全零（`0000000000000000000000000000000000000000`）表示该提交在剔除超过 20 MB 的 blob 后变成空提交，被 `git filter-repo` 丢弃。

## 生成方式

每个上游独立执行：

```bash
git clone <上游地址> work
cd work
git filter-repo --strip-blobs-bigger-than 20M --to-subdirectory-filter <等级>/<目录> --force
# 生成 work/.git/filter-repo/commit-map（old → new）
```

随后把重写后的默认分支历史以 `--allow-unrelated-histories` 合并进本仓库 `main`，合并不会改变已重写提交的 SHA，因此对照表在合并后依然有效。

## 用法

- 在上游仓库看到某个提交 `OLD`，想知道它在本仓库的位置：在本目录对应 `.tsv` 中查 `old=OLD`，得到 `new`，再执行 `git show <new>`。
- 在本仓库 `git log` 看到某条历史提交 `NEW`，想找上游原始提交：查 `new=NEW` 对应的 `old`，到上游仓库执行 `git show <old>`。

## 注意

- 对照表由每日同步 workflow 自动刷新；上游无新提交时内容保持不变。
- 本目录只覆盖各上游**默认分支**上可达的提交；上游未合并进默认分支的其他分支、标签不并入 `main`，也不会出现在对照表中。
- 若上游强制改写了自己的历史，重写后的 SHA 会变化，对照表也会随之更新。
