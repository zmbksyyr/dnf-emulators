# V34 客户端源码

Star 目录包含登录器、注册入口、大区配置、启动诊断和前端。构建前按 Star/README.md 导入本机素材。服务器地址示例使用文档保留地址。不要提交客户端二进制、图片、账号配置、日志或存档。

## 生成界面修改

在独立目录执行以下命令。输入文件分别是修改前的 V34 客户端和从同版 PVF 原样导出的 ui/warpgate/warpgate.xui。保留原始换行和填充。

    python stage_ui.py DNF.exe.original warpgate.xui stage

脚本校验输入和输出摘要，只写入全新目录。镶嵌成功后选中徽章子页。无名镇按钮使用服务端 QuestCatalog.NamelessWarpFlag 的 29998 标记，角色不需要实际完成该任务。菜单需通过已有 PVF 工具写回对应路径。脚本不会安装、修改原始客户端或覆盖已有补丁。

## 背包金币栏

从同版 PVF 导出 ui/inventory/inventory_bottom_2021.xui，保留 UTF-16LE 或 UTF-8 编码，在独立目录执行以下命令。

    python stage_inventory.py inventory_bottom_2021.xui inventory_bottom_2021.new.xui

脚本仅调整 9304 金币文本的位置、宽度和字号，右边界保持在 241。支持十位金币数、千分位和单位。已有输出文件、已修改控件或不匹配的版本会停止写入。核对后使用本机 PVF 工具将新文件导入原路径，并按下节复检。

## 启动索引

请使用与目标客户端配套的 DnfBridge 和 V34Boost 组件。将 Sync-V34Boost.ps1 放在 DNF_SEASON4_OB_V34.1.6.0 的上一级。退出客户端并备份后，部署客户端改动时运行 ./Sync-V34Boost.ps1 -Refresh。版本不匹配时停止部署。启动后检查 2.0登录器/Logs/launcher.log 中本次启动的 V34 index valid=True 记录。仓库不含组件、游戏数据或整包。

## 刃影之歌的活动脚本

使用同版本原始二进制脚本，按 blade_v34.json 列出的相对路径放入输入目录。文件为每条 5 字节的原始脚本数据。输入目录和新建的输出目录分别用 original 和 staged 表示。

    python stage_blade.py original staged

工具在写入前校验 86 个文件的输入与输出摘要。若已有不同版本的补丁，请先核对差异。生成内容包括三个征服者的汇总任务、80 件活动魔法师装备、两份套装索引、绿都的两扇门和疑惑之村的左门。活动套装沿用独立编号 14999，无额外史诗套装加成。输出需要用已有编辑工具合并回对应的客户端。工具只写入全新目录，保留输入和已安装游戏。
