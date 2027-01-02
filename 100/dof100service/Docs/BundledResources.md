# 配套资源与本地 PVF

Git 提供五个运行资源，见 [资源清单](../Server/Data/resource-manifest.json) 的 `IncludedInGit` 字段。请将与客户端一致的 `Script.pvf` 放到 `Server/Data/Pvf/`，或通过 `Resources:Pvf` 指定自己的文件。Git 检出和源码 ZIP 都不包含 PVF。仅启动服务端无需安装客户端。

## 智能队友

城镇和攻坚营地的候选、邀请、跟随及临时队伍栏直接使用原有 PVF 的职业和普通装备。无需修改 PVF 或另装时装包。没有匹配的副本地图时，服务端日志显示 `TownEnabled=true` 和 `Available=false`。选图时隐藏随行者，回城后恢复。原版剧情友军和消耗道具召唤的人偶继续走原有规则。

### 可选的副本出战与专属时装

[成品构建](Distribution.md) 会把 `CompanionMaps.json` 和 `CompanionMaps.json.sha256` 放进 `dist/Server/Data/Pvf/`。前者记录 5,497 个地图别名和空闲 AIC 槽位。后者记录配套 **Script.pvf** 的 SHA256，清单中另有两份映射文件各自的大小和摘要。

1. 服务端与每个玩家客户端都要使用含智能队友资源的同版 PVF。仓库映射对应 303665221 字节的版本，SHA256 为 `7AC73C9FE50AA5D80E50B4C52D39AAD457EC0E7C54CCFCD86E5C7493D6FBF671`。外观另需客户端安装配套 NPK，见 [安装脚本](../Tool/Install-CompanionFashion.ps1)。
2. 使用自建 PVF 时，将 [资源构建工具](../Tool/Build-CompanionPvf.ps1) 生成的映射、指纹和对应的 PVF 成套部署。两份映射文件和 `sk.dat` 必须放在实际启用的服务端 PVF 旁。只改指纹无法补齐客户端的地图、AI 脚本和外观。
3. 运行 [CHECK_RESOURCES.bat](../Tool/Commands/CHECK_RESOURCES.bat) 检查指纹。缺映射或指纹不匹配时，预检会告警，智能队友无法出战。基础服务仍支持旧版 PVF。更换后重启服务端和客户端，在城镇普通聊天输入 `ai status` 查询设置，输入 `ai auto` 开启自动补位。

配套地图中的智能队友会跟随玩家换房。客户端确认载入后，后续新房只补派已阵亡或已离场的成员，返回缓存房不再刷人。自建地图如果明确将队友配置为不随行，可在该地图的 `CompanionMaps.json` 条目中设置 `"Follow": false`，下个新房会重新派出这些队友。省略该字段时沿用配套地图的随行行为。

## 典藏 1.7 活动资源

源码库不含客户端 PVF 和典藏压缩包。需要补齐活动资源时，使用 PowerShell 7.5 及以上版本和 .NET 10 SDK。将 `$archive` 指向本地典藏 1.7 源码 ZIP，`$client` 指向尚未合入活动的 37.9.13 客户端目录。输入 PVF 必须与上文的 `7AC73C9F…` 版本一致。

```powershell
pwsh -File Tool/Build-Festival17.ps1 -Archive $archive -Client $client
```

脚本核验原包及合并器，编译服务端依赖，然后分两步添加礼盒正文和活动索引。客户端目录中的 `Script.FestivalItems.pvf` 是中间文件，`Script.Festival17.pvf` 是供核验的候选文件。脚本保留原有 `Script.pvf`。部署时确保服务端与客户端使用相同的最终文件。

默认不打入强者之路和精灵宝戒战斗卡的扩展资源。更换 PVF 后，原版智能队友副本映射的指纹会不匹配，此时仅支持城镇随行。真人组队不依赖智能队友映射。

## 预检与版本

预检检查 PVF 是否存在且非空，并核对明确配置的 `Resources:PvfSha256` 和 `Gameplay:ClientDirectory`。默认频道脚本、sk.dat、解码配置按清单核对大小和 SHA256。使用配套参考 PVF 和匹配指纹时，还会检查映射与指纹文件的大小和 SHA256。自建 PVF 可用自己生成的映射，Host 负责解析封装、校验地图条目和必需业务资源。预检不会输出读取配置的内容。详见 [Setup](Setup.md)。

历史 SK 输入大小 302793466 字节，SHA256 为 `8D305CF207B2372A4E73FD308F3964ECCFCDCD65F7A2F097B22C42C70EF3A465`，封装为 `client100_sk_nkpi`。曾核对服务端与客户端逐字节相同，完成只读解析和 full 资源回归。sk.dat 来自配套客户端。频道文件和读取配置来自可运行的服务端资料。历史 NKPI 输入大小 300635816 字节，SHA256 为 `C54B5AE9845E068D6AB9F5EC03CF2B6D5984DABC3539ACF9231384CEF8DB8348`。这些历史版本和此前登记的 `4CA336BC…` 版本均与当前队友指纹不同。

## 可选赛丽亚商品派生文件

按维护者要求另存的赛丽亚商品版本基于上述原始SK输入生成，大小302457508字节，SHA256 `6D3791116A6242C4BDDB39726650BE77AC95EE19EA7679FE7FBE28B1240CC60F`，沿用相同sk.dat。仅新增原索引15所指的 `ItemShop/EquipmentShop7.shp`（NPC2、两商品），对490016727与490016725追加金币价格1，并将后者使用上限及`levelUpByTable`上限85改为99。原任务券内容、其余资源和2030到期时间保留；封装另存重排导致整文件摘要变化。

这是未激活的本地派生产物，不替换默认原始PVF，不修改运行清单或编译启动入口，也不随Git提供。客户端与服务端实际使用时应选择同一版本。已完成两次独立生成的字节一致性、修改条目读回及服务端资源验证；客户端商店和使用UI仍待用户验收。商品与胶囊业务边界见[商店模块](Modules/Commerce-04.md#赛丽亚dpl商品与直升100胶囊)。

## 仓库与交付范围

保留 `.gitignore` 和 `Server/Data` 的五个精确资源例外。`Script.pvf` 由Git忽略，普通 `git add .` 不应加入PVF，禁止使用 `git add -f` 或修改忽略规则重新跟踪它；该边界不扩展到其他资源。Git检出与 `git archive` 源码ZIP均不包含PVF，运行前按上面的路径自行补齐。

此前含四个资源的Repository交接包属于历史交付范围，本次Git范围调整不表示历史包已被更改。原包 Checks、file-manifest.json 和 SourceOrigin 的历史文件摘要不参与运行，不能当作当前Git文件清单。本地[程序发布工具](Distribution.md)同步五个配套文件，并在本地有 PVF 时将它一并复制到成品目录。自动更新包排除 PVF。

客户端EXE/DLL、启动器二进制、NPK、玩家数据、原始抓包、dump及个人配置不随Git交付。使用配套客户端是独立事项；只启动服务端无需安装客户端。

## 来源与许可记录

当前Git资源范围根据维护者要求排除Script.pvf，其余五个精确资源例外保留。资源的权利和授权范围不由服务端代码的许可证推导，也不由打包行为改变；此候选没有附加或声称第三方游戏资源的新许可证。顶层源码许可仍为PENDING，见[LICENSE_STATUS](../LICENSE_STATUS.md)。保留[第三方来源通知](../THIRD_PARTY_NOTICES.md)。
