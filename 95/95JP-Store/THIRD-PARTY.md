# 第三方许可与来源说明

此文件按现有源码注释及先前发行包保留的声明整理，不为整个服务端指定新的许可证。原源码快照未提供全库 `LICENSE`；仓库管理员需自行明确整体授权范围。

## S5A9GmTool

服务端内嵌 GM 网页的功能范围与接口设计迁移自 S5A9GmTool（作者 rewio）。页面与接口在服务端适配，数据访问复用服务端模型、PvfLib 与开发 GM 命令。以下许可全文恢复自先前发行包中保留的第三方声明。

`Server/DfoServer/Network/Management/ImagePack/*`（NPK 读取、名称解密、图像解码、PNG 编码）和 `GmItemStatSpecs.cs`（物品属性映射表）移植自同一项目，修改了命名空间和可见性，文件头保留来源说明。

```text
MIT License

Copyright (c) 2026 rewio

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the
following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial
portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT
LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO
EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE
USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## Boost.Random

`Server/DfoServer/Game/Inventory/Services/BoosterBatchRandom.cs` 中的 BTRD 拒绝采样改写自 Boost.Random 的 `binomial_distribution.hpp`。该文件完整保留 `Copyright Steven Watanabe 2010` 与 Boost Software License 1.0 文本，分享和修改时继续保留。

上游位置：<https://github.com/boostorg/random/blob/develop/include/boost/random/binomial_distribution.hpp>

## 构建依赖与游戏资源

主项目通过 NuGet 还原 Microsoft.Data.Sqlite 10.0.9、SQLitePCLRaw.bundle_e_sqlite3 3.0.3 及其传递依赖，并引用 ASP.NET Core 框架；ArchitectureCheck 使用 .NET SDK 自带 Roslyn。此源码包不携带 NuGet 二进制或完整依赖许可汇编，发布编译后的发行版时应保留对应依赖要求的许可声明。

PVF、游戏客户端及玩家存档不在本包中；本说明不授予这些外部资源的分发许可。
