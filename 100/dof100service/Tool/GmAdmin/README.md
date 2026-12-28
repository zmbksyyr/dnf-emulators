# GM 的 Vben Admin 前端

GM 使用 [Vue Vben Admin 5.8.0](https://github.com/vbenjs/vue-vben-admin/tree/eb059dbf0380df97d21d1975994949d91417fb70) 的布局、菜单、页签、面包屑、工作台和主题。Workspace.vue 直接使用官方 WorkbenchHeader、WorkbenchQuickNav、Card、VbenAvatar、Badge、Progress、VbenButton，保留游戏特有的头像图集和数值编辑控件。授权见 [Vben-LICENSE.txt](../../Server/GmWeb/Vben-LICENSE.txt)。保留原 GM 的表单、角色上下文、API 和提交校验。Vue 通过原有页面按钮切换功能，桌面、窄屏和存档副本共用一份数据。

常规发布随 Server/GmWeb 一起分发预编译好的 js/vben-admin.js 和 css/vben-admin.css。游戏服和访问者无需安装 Node 或 pnpm，也无需启用新端口、外部 CDN 或单独的前端服务。仅修改 GM 业务样式或脚本时无需重编 Vue。

## 重编 Vue

以下命令从 S9A1 目录运行，开发机使用 Node 24 与 pnpm 11。首次获取框架源码时需要联网。已存在的 Work/vben-official 应保留在指定提交，版本不符时构建会停止，避免误用其他版本。

```powershell
$revision = 'eb059dbf0380df97d21d1975994949d91417fb70'
if (-not (Test-Path -LiteralPath Work/vben-official)) {
    git clone --filter=blob:none --no-checkout https://github.com/vbenjs/vue-vben-admin.git Work/vben-official
    git -C Work/vben-official checkout --detach $revision
}
Push-Location Tool/GmAdmin
try {
    pnpm install --ignore-scripts --frozen-lockfile
    node node_modules/vite/bin/vite.js build
} finally {
    Pop-Location
}
```

构建在 Work/vben-official/node_modules 下为组件依赖建立目录链接，用 Tailwind 扫描使用到的官方组件。生成的 theme.generated.css、本机依赖和 Work 不随 GM 部署。图标直接打进浏览器文件。

## 调试与发布

本服模式由 PageFrame.vue 把原有 #content 整体放进官方 Page 与 Card，首页仍由 Workbench 渲染。顶栏展示角色或管理范围，页面内的发送对象与确认框仍由各业务模块决定。角色成长的 11 个动作全部直接展开；发送页与装备弹窗共用「优先入包」勾选，勾选时先入包、确认容量不足后自动改邮件，未决请求按原请求号续发。存档副本沿用独立的工作区和提交路径。

| 源码 | 对应样式 | 范围 |
| --- | --- | --- |
| PageFrame.vue、controls.js | vben-pages.css | 功能页容器、对象标识、表单命令和弹窗 |
| Lists.vue | vben-lists.css | 物品发送、邮件、任务、市场、副本规则、道具查询和账号管理 |
| Characters.vue | vben-characters.css | 词条、试衣间、仓库、未央、佣兵、婚姻、攻坚与周常、会员契约 |
| Settings.vue | vben-settings.css | 存档、活动、公会、掉落、赠送、通关、内辅、热更新、拍卖行机器人、拾取播报和自循环商店 |

列表在原生导航事件内测量页高，外层样式必须与可见面板同步。带有原生表单的 Vben Tabs 要保留节点，避免切换标签时清除输入或解除业务脚本的事件绑定。仅将纯 Vue 控件放在 .vb-ui 内，避免清除游戏专用的图集和布局规则。

执行 `node Tool/Test-GmComplete.cjs --layouts` 在 320、390 和 1440 像素宽度下检查 27 页及设置子标签。可用 `GM_TEST_WEBROOT=dist/Server/GmWeb` 指向已打包目录。该命令拦截所有请求，用模拟数据检查布局和导航，无需启动游戏服。

- App.vue 负责导航、收藏、主题、页签和工具菜单。js/workbench.js 提供分组及中文别名，js/work-tabs.js 恢复已有收藏和页签。工作台用 CSS 的 revert-layer 隔离旧版标签规则，优先使用官方主题。js/overview.js 负责独立背包入口和返回。独立业务样式位于 Server/GmWeb/css/vben-*.css，vben-admin.css 由 Vite 生成。
- 已装 Playwright 的开发环境可在 S9A1 下设置 `$env:GM_TEST_BROWSER_CHANNEL='msedge'`，运行 `node Tool/Test-GmTabs.cjs`、`node Tool/Test-GmComplete.cjs`、`node Tool/Test-GmWorkspace.cjs`。测试用模拟接口。
- 归档发布沿用现有打包流程。只更新本机正在运行的 GM 时，先将 Server/GmWeb 内的静态文件同步到 dist/Server/GmWeb，再运行 `./Tool/Pack-GmWeb.ps1 -WebRoot dist/Server/GmWeb`。此命令会改写入口和生成带内容哈希的资源包，只能用于发布目录。
