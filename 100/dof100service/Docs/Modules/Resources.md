# 资源读取与业务查询

入口：[PvfResourceProvider](../../Server/src/Serve100.Infrastructure/Resources/PvfResourceProvider.cs)、[LocalCharacterTemplates](../../Server/src/Serve100.Infrastructure/Resources/LocalCharacterTemplates.cs)、[LocalTownRoutes](../../Server/src/Serve100.Infrastructure/Resources/LocalTownRoutes.cs)及[LocalDungeonCatalog](../../Server/src/Serve100.Infrastructure/Resources/LocalDungeonCatalog.cs)，底层NativePvf100保留原许可/来源。

Resources.Pvf/ClientProfile从配置的只读路径加载；Git提供三个配套资源，运行前需自行提供匹配PVF，默认放在 `Server/Data/Pvf/Script.pvf`，见[配套资源](../BundledResources.md)。需要对应封装时显式提供profile，没有内嵌替代密钥。模板生成角色初始属性并记录资源hash；存档属性不会因换PVF默认重算。城镇资源查询当前只支持已实现区域对，不因为存在其他区域文件就允许任意进入。

## 原始归档、类型化目录与所有权

原始归档（rawArchive）负责封装/格式识别、文件与字符串索引、token、原始边界和底层分块读取；类型化业务目录（typedCatalog）负责解释本版字段、建立已实现领域的定义与查询规则。当前两类实现都在 Infrastructure/Resources，Game 通过实际业务接口读取类型化结果，不引用 NativePvf100 或自行解释 token。Protocol 负责 wire 排列，资源目录不持有在线角色、副本状态或写入玩家库。

Host 显式装配同一 `PvfResourceProvider`，provider 持有并释放自己的 `PvfArchive`；LocalCharacterTemplates、LocalTownRoutes 和 LocalDungeonCatalog 借用 provider，各自保存所属领域的只读定义，不关闭共享归档。新目录显式接收实际需要的共享依赖，不暗中创建第二套归档或全部领域目录，不把 Host/运行容器用作业务查找入口。

资源只有一个生命周期 owner。新增并发读取或预热任务须保证所有借用结束后才释放 provider，并把取消、失败及停服等待纳入同一生命周期；借用者不释放归档，已释放资源也不能继续被后台任务使用。同一轮测试可复用已经验证的只读归档和目录，数据库、会话、端口及可变业务状态继续隔离。复用不能绕过输入身份核对或让某个用例关闭其他用例仍借用的资源。

## 读取、缓存与输入更换

当前 provider 公共接口的单项读取预算不超过 1 MiB，验证条目大小及实际读取长度；NativePvf100 分块缓存上限为 32 MiB。该上限只覆盖分块缓存，不是归档索引、字符串、目录及整个进程的总内存上限。修改 PVF 格式先验证有界读取、格式识别、索引、引用路径及句柄释放；修改业务字段再追对应类型化目录、规则和匹配客户端消费者。缺少必需字段、畸形引用或不匹配明确失败，不缓存残缺结果，不用空资源制造通过。

新增缓存、工作集合、预热、后台队列或任务都要写明 owner、条目/字节容量、淘汰与失效条件、取消以及退出收尾。缓存属于 provider 或对应目录实例，不使用无界全局 cache，不以无界后台解析或队列换取局部请求耗时下降。可共享数据保持只读；快照变化后不能沿用旧索引，操作内临时索引在本次操作结束时释放，不随在线角色长期保留。

当前目录首次解析后复用，不提供在线热更新；底层读取发现已打开源发生变化会拒绝并要求重建 provider。资源替换按正常停服、更换、重新校验及重启处理，不能将新原始归档与旧类型化定义混用。内容缺失、格式无效或容量超限明确区分；取消/失效后不发布迟到的定义或业务结果。

Git继续交付三个精确路径与登记字节：`Server/Data/channel_info.etc`、`Server/Data/Pvf/sk.dat` 和 `Server/Data/Pvf/Client100Profile.json`。`Server/Data/Pvf/Script.pvf` 保留为本地只读输入，Git忽略且禁止重新跟踪；全新检出由用户自行补齐匹配原始文件。保留[resource-manifest.json](../../Server/Data/resource-manifest.json)的四项文件大小、SHA256及 `IncludedInGit` 标记，以及[CHECK_RESOURCES.bat](../../Tool/Commands/CHECK_RESOURCES.bat)完整性校验，包含整份本地Script.pvf的SHA256。清单证明配套输入的字节身份，格式/字段与玩法合法性仍由解析和业务规则验证；资源有意更换时同步清单、来源与实际兼容验收。精确Git交付例外不扩展到其他客户端、密钥、玩家库、抓包或本机配置，不输出解码配置内容。

## 当前缓存与目录预热

PvfResourceProvider共用文本与原生块缓存。同一键的首次读取共享已登记的加载结果；缓存锁仅保护LRU、在途登记、准入及关闭状态，磁盘读取、解包、文本解码和共享结果等待在锁外完成。默认文本最多4096条/4194304字符/8个不同键在途加载，单篇超过1048576字符可返回但不缓存；块最多4096条/32MiB/2个不同键在途加载，超大块同样不保留。原始Read仍返回独立byte[]，不会把可变块缓存暴露给调用方。失败释放在途项，不保留成功缓存，后续调用可以重试。

每次Read、ReadText与ReadIndex均校验调用方maximumBytes（0至1MiB）及条目原始大小，文本命中也不能绕过较小预算；Probe保持1MiB上限和原始内容hash。读取前后检查当前PVF尺寸/修改时间，命中旧文本也拒绝已变化的来源；该检查不是内容指纹或资源热替换承诺。资源替换须停止旧owner、重建Provider和职业/城镇/副本快照，存档不自动重算。单个PvfArchive只允许一次Load，避免跨PVF复用对象时保留旧本地化表；打开失败由Provider释放失败实例后用新实例重试。格式、封装/profile、校验及缺输入拒绝仍使用既有解析器。

商务启动预热有两个明确的内部目录例外，公共接口仍保持上述1MiB限制：`etc/(r)cerashop.etc`只允许最多2MiB原始正文及2Mi字符，原生脚本在追加每个token前检查解码预算；`equipment`索引只允许最多4MiB原始正文，供普通奖励、存量装备和特殊模板目录共同预热。固定随库PVF的这两项分别为1327125字节/1094923字符与2124850字节。大商城表单独保留最多1条/2Mi字符；商务文本缓存最多4096条/8Mi字符，索引缓存最多8类，文件损坏或预算失败直接使预热失败，不作为不支持某件商品而忽略。完整商品表在启动阶段解析并冻结，原生单行中的多条九字段recovery商品均被扫描；handler只查准备好的目录，不读取PVF。

Provider读租约覆盖归档打开、目录查询、原始复制、解码及缓存命中；关闭拒绝新租约，唤醒缓存准入等待方，排空登记加载和既有读租约后才释放句柄。重复Dispose等待同一关闭完成。底层归档由Provider管理生命周期，不在归档读取中并发调用Load/Dispose。缓存额度仅限制常驻缓存与不同键加载数，不代表调用方对象、解码临时分配、封装内存映像或进程总内存上限。

职业、town38路线、格兰普通副本、16个职业的技能与成长、任务和商店目录以不可变业务快照查询，在开始监听前完成准备。启动还只读查询存量普通资产、邮件及特殊资产的模板ID，预热对应物品，以及已接入奖励的商店价格、分解产物及其模板；Handler不在请求中解析PVF。缓存不会新增玩法权限、改动串行命令/事务合同、预生成掉落或消耗玩家随机数。后续热资源只按实际接入功能加入准备；当前机制不套用其他工程的历史耗时收益。

实现参考Serve100提交fd59e68的ResourceReadCache、ResourceCatalog文本策略及NativePvf100块缓存，来源与本地适配记录见[读取器说明](../../Server/src/Serve100.Infrastructure/Resources/NativePvf100/README.md)和[第三方通知](../../THIRD_PARTY_NOTICES.md)。[ResourceCacheTests](../../Server/tests/Serve100.Tests/ResourceCacheTests.cs)使用独立多块合成PVF，覆盖实际Provider的文本/块共享与异键进度、LRU预算、失败重试、资源变化、打开及关闭排空、句柄释放；内部小预算和暂停观察器只用于合成验证，生产默认不安装。

## 查询与批处理算法

Handler 只适配业务调用，不反复扫描整份 PVF、临时解析奖池或持共享状态锁做大量资源计算。资源解析和批量规划使用已验证的只读目录及不可变业务快照，提交前由原 owner 重新核对资格与版本；随机结果、整批原子性、完整实例和槽位顺序按[资产约束](../AssetRules.md)保持。

调整查询、材料或奖励算法先检查输入规模、重复扫描/排序和中间快照，再在相同输入、资源和行为条件下比较完整链路耗时（elapsed）、分配（alloc）及保留/驻留内存。操作内候选、索引和工作集合有界并保留完整堆叠条件、随机语义、奖励顺序和容量拒绝规则。小集合且非热点保留简单数组/顺序扫描，不机械改成字典，也不凭局部微基准推断整服容量。

算法或缓存变化同时检查冷/热路径、最大合法输入、取消/旧 owner、输入失效、内存上限、无关玩家并发和停服释放。完整响应与低频预算见[并发、事务与响应延迟](../ConcurrencyAndLatency.md)。全局锁拆分、后台持久化或归档索引布局调整按独立专项处理，不把普通功能任务扩大成无关重构。

## 验证边界

basic使用独立合成资源；full读取匹配实际资源，原始回放须显式提供原始证据目录，未提供时不声称原始兼容通过。资源更换后的实际兼容及UI须重新记录，不套用历史客户端观察。输入配置见[Setup](../Setup.md)，原始研究材料不随公开仓库提供。

本页新增的缓存、批处理和生命周期规则约束相关修改，不表示所有优化、压力测量或新资源目录已经完成。当前已实现领域和 UI 边界仍以[Features](../Features.md)及所属模块为准；低影响文档整理检查真实链接与路径，不通过构建或服务重启扩大验证范围。
