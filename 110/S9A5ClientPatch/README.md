# GameNative 与多开插件

GameNative 为匹配的 Windows x64 客户端提供日志、网络限制、异常转储和插件加载。客户端引导载入 `GameNative.dll` 后同步调用 `Initialize`，在进入游戏前完成插件初始化。

## 编译

使用安装了 C++ 桌面开发组件和 Windows SDK 的 Visual Studio 2022 打开 `GameNative.sln`。选择 `Release | x64` 并生成解决方案。只需宿主时可单独生成 `GameNative` 项目。

生成目录为 `build`，其中包含 `GameNative.dll` 和 `plugin/MultiInstance.dll`。仓库已包含 MinHook 的 x64 源码。分发宿主时请附带 [MinHook 许可证](third_party/minhook/LICENSE.txt)。

## 启用

确认客户端已支持 `GameNative.dll` 并关闭客户端。备份要更新的文件，将宿主放在客户端根目录，需要多开时将 `MultiInstance.dll` 放在 `plugin` 目录。保留已有插件和配置。

### 日志配置

将 [client.ini.example](client.ini.example) 和 [GameNative.ini.example](GameNative.ini.example) 复制到客户端根目录，去掉 `.example` 后缀。已有配置时只合并需要的项。修改后从下次启动生效。缺项默认开启，显式配置时仅 `1` 开启，`0`、空值和其他值关闭。

| 文件 | `[Logs]` 配置项 | 作用 |
| --- | --- | --- |
| `client.ini` | `Console` | 同时控制客户端和宿主的控制台输出 |
| `client.ini` | `File` | 记录客户端原生日志至 `logs/client-*.log` |
| `GameNative.ini` | `File` | 记录宿主初始化、网络限制和插件消息至 `logs/GameNative-*.log` |

三个开关全部设为 `0` 可关闭上述文本输出。网络限制、插件加载和首次异常小转储仍生效。

### 插件

在 `client.ini` 的 `[Plugins]` 段使用空闲编号登记插件。DLL 按登记行顺序加载，文件名相对于客户端的 `plugin` 目录。删除登记项会在下一次启动停用对应插件。回退时还原本次备份，并移走本次新增的配置文件。

## 外部 DLL 接口

插件需遵循 [plugin_api.h](plugin_api.h) 中的 x64 SPV1 1.0 接口，以 C 链接名导出 `ClientPatchPluginVersion` 和 `ClientPatchPluginInit`。插件可调用 `ClientPatchWriteLog` 写入宿主日志。初始化返回 `FALSE` 表示插件已完成回退，宿主继续载入后续插件。发生异常时引导终止启动。

MultiInstance 将两把客户端命名互斥体按进程隔离，只调整启动判重时的窗口查找。普通互斥和其他查窗继续使用 Win32。多账号同时在线还取决于服务端的会话策略。
