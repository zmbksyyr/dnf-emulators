# NativePvf100资源读取

保留原DNF-100CN-PVF / DNF-100CNGM来源代码、LICENSE、SOURCE-SHA256与Copyright (c) 2026 rewio署名。本项目导入后的namespace和外部只读profile传入等改动由SourceOrigin及主仓库提交记录；SOURCE-SHA256继续记录原上游身份。

PvfArchive.Load/Open在封装分支接受显式外部profile路径，长度上限64KiB。真实配置不嵌入源码或程序集；资源只读。该子库许可不延伸到外部解码材料和游戏资产。

当前Runtime通过PvfResourceProvider使用它。使用方法和外部路径见根Docs/Setup，合成资源与Profile回归见Tests。
