# DNF GM 工具（.NET 3.5 + Miniblink）

面向 DNF 服务端的桌面 GM 工具：WinForms 宿主 + Miniblink 内核（Blink 60）承载 Vue 3 免构建前端，
直连 MySQL 完成账号、角色、背包、邮件、活动等日常运维操作。

## 功能

- **账号与角色**：账号检索、改密、GM 标记、封禁/解锁、角色与背包修复
- **背包与装备**：装备查询与发放、背包格子处理、NPC 商店 / 任务 / 活动配置
- **PVF / NPK**：解析、校验、增量加载与差异对比
- **数据库**：多连接管理、批量查询合并、整库与单角色备份 / 恢复
- **登录器与服务端**：客户端路径、区服地址配置，服务端常用操作

## 目录结构

```
src/GmTool.Host        WinForms 宿主、Miniblink 嵌入、窗口与菜单
src/GmTool.Core        业务 Service、GmApiDispatcher（前端接口总表）、数据模型
src/GmTool.Tests       单元测试（控制台）
frontend/              Vue 3 免构建页面（js/ 下按模块拆分，css/ 主题）
devtools/              版本递增、模板检查、真机冒烟脚本
config/                数据字典与内置配置
vendor/                第三方依赖（MySql.Data、Newtonsoft.Json、Renci.SshNet 等）
OfflineCharFinder/     离线角色查找小工具
```

## 编译

```bat
"C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe" ^
  GmTool.sln /m /t:Build /p:Configuration=Release /p:Platform=x86
```

- 目标框架 .NET Framework 3.5，平台必须为 **x86**
- 以下第三方二进制体积较大，未纳入仓库，编译/运行前从发布包补齐：
  - `vendor/miniblink/node.dll`（Miniblink 内核，约 33 MB）
  - `vendor/mysql55/`、`vendor/mysql57/` 下的 `mysql.exe`、`mysqldump.exe`

## 开发约定

- 前端为免构建页面，直接改 `frontend/`；Miniblink 基于 Blink 60，**不支持** `?.`、`??`、`flat()`、
  flex `gap`、`position: sticky` 等新语法/属性
- 源码混用 CRLF/LF 且部分文件为 GBK 编码，`.gitattributes` 已关闭换行符转换，改动时请保持原文件编码与换行
- 版本号（`src/GmTool.Core/Utils/AppVersion.cs`）格式为 `日期_序号`，发布前用 `devtools\bump_version.ps1` 递增
- 单元测试：`src\GmTool.Tests\bin\Release\GmTool.Tests.exe`
- 前端模板检查：`node devtools\tplcheck.js frontend`

## 说明

本项目仅用于自有/授权服务器的运维管理，请勿用于未授权环境。
