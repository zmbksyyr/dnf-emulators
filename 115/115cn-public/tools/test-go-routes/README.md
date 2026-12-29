# 2026-12-30 请求处理回归

以自修版 e9d71c4 为底，参考 20261229 用户提供的《太初之路 Go 服务端完整源码》中的行为与测试场景，按现有 C# 处理器、PVF、持久化和回包实现。未引入 Go 程序、独立脚本库或玩家数据。本次不实现审判难度。

在服务端仓库根目录运行（.NET 10，使用匹配的测试客户端三件套和独立缓存目录）：

```powershell
dotnet run -c Release --project tools/test-go-routes/Routes.csproj -- <Client> <Cache>
```

测试使用临时 SQLite 角色及模拟时钟，不连接游戏服。失败会抛出异常并以非零退出。

| 测试 | 参考 Go 入口 | 覆盖 |
| --- | --- | --- |
| Armory | armory_create.go | 按融合部位匹配 C2266，两种支付、混合批次、重放、拒绝和事务回退；样本为本版 PVF。 |
| Life | internal/tutorial/character_life.go、channelprobe/character_life.go | 普通单人复活只重发成功确认；跨死亡、换房及跨选角不能复用。退出副本的迟到请求只能补发一次同区刷新。 |
| Preferences | skill_guides.go | 同一选角的 C1532 序号只能提交一次；仅已配满的 3+5 VP 页在 N1485 中补足已选技能提示，不改旧计数。 |
| Quests | main_story_skip.go | 主线确认限时一次；事务内复核预览集合，保留满级同账号历史规则。 |
| Michaela | solo.go | 米歇尔、狄瑞吉各用真实普通奖励表和构造的冻结奖励验证满邮箱回退、失去队伍后城镇补发、周限和跨周去重。保留现有背包优先、溢出邮件规则。 |

这些是处理器和存储测试，不能代替实际客户端界面、完整通关和跨机验证。
