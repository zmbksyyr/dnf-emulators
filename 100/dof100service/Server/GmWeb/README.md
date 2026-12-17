# S9A1 网页 GM

在控制台首页按用途选入口。两个入口都只在本机使用。

| 入口 | 操作对象 | 保存方式 |
| --- | --- | --- |
| GM 完整版 | 本服整库的独立副本，使用本机已安装的成品 GM 页面和处理程序 | 默认仅保留副本，明确选择写回才替换本服整库 |
| GM 工具 | 启动中的 S9A1，使用本项目的网页接口 | 操作成功即在本服生效。部分操作要求所有账号退出 |

## GM 完整版

1. 本服至少正常启动过一次并已有 `dist\Server\runtime\data\players.sqlite3`。建议先停服，再点控制台 **GM 完整版**。也可以直接运行 `dist\GM\GmStudio.exe`，不用先开成品服。
2. 程序复制本服的整份存档，在 `dist\GM工作区\本地组件` 启动独立服务，然后打开浏览器。关闭网页后可在编辑器点 **打开 GM 网页**。
3. 点 **查看存档和记录** 打开本次 `dist\GM工作区\存档\时间戳-编号` 目录。`编辑前` 和 `已编辑` 分别保留两次快照。`操作记录.md` 记录网页写请求、状态、变化表和列。快照间也可能包含后台变化。没有变化或操作被拒绝时，无法推断成功时的写入字段。
4. **只保存副本并退出** 会停止隔离服务并保存快照。关浏览器不会写回。**写回本服并退出** 需要确认，且本服已停、原库未变、S9A1 存储校验通过。通过后保留应用前备份并写入全部账号和角色，不能按角色合并。若提示原库变动，请保留副本，基于最新库重新编辑。
5. 工作区含玩家数据和本机组件，请勿公开分发或上传。游戏中能否显示、装备、结算或同步取决于 S9A1 对相应数据的支持。写回不替换成品服存档，也不移植服务端配置或游戏协议。

### 本机依赖

保留与 S9A1 同级的 `service100`、本机启动器设置、有效客户端目录及匹配的本地资源索引。独立编辑器使用 .NET 10 Windows Desktop 和 ASP.NET Core 运行时。首次运行需要准备组件和索引，索引不足会影响检索和试衣间。更新本机组件前应关闭编辑器，另存旧工作区，避免混用版本。

`Tool/Build-Dist.ps1` 在本机 GM 引用齐全时发布 `Tool/GmStudio`。默认引用同级 `_gm_extract/full/login` 和 `service100`，独立编译可指定 MSBuild 属性 `GmSdk`、`GmInstall`。二进制与存档不入库。

## GM 工具

控制台启动 S9A1 时附加 `--gm-web`。就绪后从 `Server/runtime/gm-web.json` 读取随机回环端口并用默认浏览器打开。手工启动 Host 时也可以显式添加此参数。仅允许本机访问，写请求检查同源和 `X-GM-Request: 1`。不要把端口转发到公网。

- UID 对应 `account.id`，CID 对应 `character.id`。本地角色编号与原生 ID 分开，写入前核对映射及创建标识。
- 原有钱包、等级、任务、仓库等操作保留各自的会话、权限与状态检查。新增直接编辑原生表的操作要求所有账号退出游戏，包含选角界面。在同一事务内检查账号占用、待处理的外部变更、刷新本服视图并检查外键。失败时取消该事务。
- 支持范围以当前服务的 `/api/capabilities` 和接口返回为准。特殊物品、交易等部分操作需用 **GM 完整版**。`Server/GmCatalog` 是本机静态参考数据，由构建脚本从 `Work/GmCatalog` 复制。掉落预览仅覆盖已采集的场景，不能据此确认游戏结算结果。
- 运行 `node Tool/Test-GmComplete.cjs`、`node Tool/Test-GmEquipmentMail.cjs`、`node Tool/Test-GmProgression.cjs` 可用模拟响应检查页面和请求。部分测试需要 Playwright 及 Chromium，可通过环境变量 `GM_TEST_BROWSER_CHANNEL=msedge` 选择 Edge。

## 来源和许可

本目录前端资源基于本机成品 GM 的 `DNF100CN.GM.WebUi`，Copyright (c) 2026 rewio，按 MIT 许可保留 [LICENSE.txt](LICENSE.txt)。完整版本随附原装 `GM-LICENSE.txt`。本项目适配代码位于 `Serve100.Host`、`Serve100.Infrastructure` 和 `Tool/GmStudio`。
