# AI / 研发接手顺序与边界

1. 先读 [README.md](README.md)、[DEVELOPMENT.md](DEVELOPMENT.md)、[PVF与NPK接入.md](PVF与NPK接入.md)、[server/README.md](server/README.md)、[host-reference/README.md](host-reference/README.md) 和 [来源与授权.md](来源与授权.md)。完整仓库内还须遵循父级 AGENT.md / CONTRIBUTING.md。
2. 唯一研发入口是顶层 `src/`、`tests/`、`build.cmd`，没有第二套开发目录。修改前读实际函数和调用方，保留有效源码、宿主参考与生成素材；不得绕过 EXE/95JP SHA256 守卫来复用旧地址。
3. PVF 唯一权威在 `resources/pvf-overlay/`。现有 HUD/菜单按控件 ID 与父容器做语义合并；不能以完整参考 XUI 覆盖目标其他功能。新增 UI 无物品登记变化，不重复登记 `.lst`。资源清单与真实文件同步变更。
4. C# 接入来自 `server/new/` 和 `server/integration.patch`。核对接收分支和 base.json，先排查已有等价功能及迁移 221/222，合并时保留现有事务、资产、会话和回包语义；不直接覆盖生产服务。
5. 构建依赖 VS2022 C++ v143 / Windows SDK；测试还需 Python 3。运行根目录 `build.cmd` 和 `tests\verify.cmd`。输出只在 ignored build；不交付 EXE/DLL/PDB/缓存、日志、数据库、凭据、完整 PVF 或开发机个人路径。
6. `installer/` 只保留安装器研发参考。保持 Installer.cs 的 .NET 2.0 兼容与现有业务逻辑；外置 PVF CLI、完整载荷和独立包清单须由维护者另行授权组装，不得说源码 ZIP 双击即用。
7. 阅读 [verification/README.md](verification/README.md) 区分源码检查、本次隔离回归、历史安装证据和尚未实机验收；不将文件检查或历史通过扩展为当前组合游戏通过。
8. 未获授权不得 commit/push、发布、部署或启动游戏。完成后检查本地 Markdown 链接、工程引用、资源映射、敏感信息；所有保留文件调整完再统一重算 MANIFEST.sha256 并对解压结果逐文件验哈。
