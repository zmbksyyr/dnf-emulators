# 资源读取与业务查询

入口：[PvfResourceProvider](../../Server/Next/src/Serve100.Infrastructure/Resources/PvfResourceProvider.cs)、[LocalCharacterTemplates](../../Server/Next/src/Serve100.Infrastructure/Resources/LocalCharacterTemplates.cs)、[LocalTownRoutes](../../Server/Next/src/Serve100.Infrastructure/Resources/LocalTownRoutes.cs)及[LocalDungeonCatalog](../../Server/Next/src/Serve100.Infrastructure/Resources/LocalDungeonCatalog.cs)，底层NativePvf100保留原许可/来源。

Resources.Pvf/ClientProfile从配置的只读路径加载；本次默认Data文件已随仓库配齐，见[配套资源](../BundledResources.md)。需要对应封装时显式提供profile，没有内嵌替代密钥。模板生成角色初始属性并记录资源hash；存档属性不会因换PVF默认重算。城镇资源查询当前只支持已实现区域对，不因为存在其他区域文件就允许任意进入。

修改PVF格式先验证有界读取、格式识别、资源索引与句柄释放；修改业务资源规则再追职业模板或城镇路线和消费者，不在Handler反复扫描PVF。缺字段/不匹配明确失败，不用空资源制造通过。

basic使用独立合成资源；full读取匹配实际输入，要求显式原始证据。资源更换后的实际兼容及UI须重新记录，不套用历史客户端观察。输入配置见[Setup](../Setup.md)，原始研究材料不随公开仓库提供。
