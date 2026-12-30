# 单机脚本与一键连招

针对桌面控制台单机模式。控制台把选中的组件写入自己的 Console/script-mods.json，开服时向本次子进程传递路径，不把 Lua 写入客户端，不从包里加载 DLL。关闭服务后修改选择，重新开服生效。关闭全部脚本时不启动子进程。不要用服务器部署脚本上传本组件或本地清单。

## 本地构建

常规方式构建服务端，五个程序集必须配套。使用 Windows x64 Python 3.12 和 lupa 2.8，在服务仓根目录运行：

    python -B -X utf8 tools/ModRuntime/test_worker.py
    python -B tools/ModRuntime/stage.py <编译好的Server目录>
    dotnet run --project tools/test-extra-combo/Native.csproj -c Release

stage.py 只用于本地构建机，将固定解释器、标准库、许可证、Lua 5.4 扩展和这套适配器放进 Server/ModRuntime，再生成 runtime.json。不会下载或安装依赖。运行时使用私有 Python，忽略用户级 site-packages 和 PYTHONPATH。与控制台的 MOD 管理改动配套。需在使用同一客户端与 PVF 的单机模式启动，不要把调试目录覆盖到已有游戏。

## 支持范围

- 直接读取目录、.dnfmod 或 ZIP 的 schema 1 / 115CN / script / API 5。组件选择、依赖与互斥，最多 32 个包、32 个活动角色；没有角色 ID 或作者白名单。逐个角色隔离 Lua，限制执行预算和可见函数。只用于可信的本机包，不是面向公网的隔离环境。
- 角色在本机城镇的临时访客投影上显示。处理 Start、Enter、定时器、Update、player.chat 订阅、到达和邀请等回调。只把允许的聊天、拜访、护送、回家等动作发给游戏层。私有状态在 Server/data/script-mods 下按包和角色独立保存。日志看 MOD、MOD-TOWN；单个脚本异常会停用相应角色，执行器超时会停止本次执行器。
- 利用普通访客装备，不复制存档装备。只管本地单角色的城镇，不含跨包替换、商店、摆摊、跨服、联机 AI、客户端战术及战斗。不要把读取了 tactics 源码当成实机施放。
- 启用有匹配职业列表的连招资源并合成后，使用原生 452 设置两个至四个已学主动技能。城镇聊天 #cs 2 存为第 2 套，#c 2 请求切换，#c 1 回原套，编号 2 至 9。编辑原生连招保存会回到第 1 套。此路径保留原生上下文，不为 453–460 提供独立快捷键、独立编辑窗或额外的跳冷却逻辑。日志看 COMBO。测试工程是处理器回归，不证明实际客户端施放。
