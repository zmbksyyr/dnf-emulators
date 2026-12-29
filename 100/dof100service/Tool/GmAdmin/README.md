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

## 控件复用

GM 网页使用 Vue 3 和 Vben Admin。Vben Core 的 shadcn-ui、其底层 Reka UI 和 VueUse 共用同一份依赖。官方模板见 `Work/vben-official/playground/src/views/examples` 的 `modal`、`drawer`、`table-action` 和 `vxe-table`。GM 直接使用官方表格模板的 VxeGrid（vxe-table 4.24.17），版本跟随上述 Vben 提交的锁文件。插件示例中的应用级 useVbenVxeGrid 还依赖演示应用的表单、国际化与请求适配。本项目由 GmGrid.vue 向 VxeGrid 提供列、当前页数据和业务单元格插槽，沿用 GM 的查询接口与角色版本校验。授权见 [VXE-LICENSE.txt](../../Server/GmWeb/VXE-LICENSE.txt)。

| 需求 | 接入点 | 复用来源 |
| --- | --- | --- |
| 数据表格 | `GmUI.grid`、`GmUI.setRows`、`GmGrid.vue` | VXE Grid 处理表头、序号、隔行色、悬停、展开详情、表头与数据滚动同步 |
| 弹窗、抽屉 | `GmUI.modal`、`GmUI.openModal`、`GmUI.closeModal`、`GmUI.drawer` | Vben Dialog 和 Sheet，单份业务表单，保留焦点与关闭校验 |
| 确认、输入 | `await GmUI.confirm(消息)`、`await GmUI.prompt(消息,初始值)` | Vben AlertDialog 和 VbenButton，取消、切换角色和重复请求均不提交 |
| 多页列表 | `GmUI.pager`、`GmPager.vue` | Vben Pagination 组件。物品与邮件保留按高度定容量，市场按相邻页导航 |
| 批量开关 | `GmUI.bulkSwitch`、`BulkSwitch.vue` | Vben Checkbox、Badge、VbenButton。业务控制器传稳定键、可选行和现有保存函数 |
| 保留表单的标签与选项组 | `PageSections.vue`、`SectionSwitch.vue` | Vben Tabs 与 ToggleGroup |
| 数值滑块与预设 | `GmNumeric`、`NumberRange.vue` | Reka Slider、VbenButton。原输入负责校验和提交 |
| 操作通知 | `notifyMessage`、`GmToast.vue` | Reka Toast。模态框内通知借助原生 popover 进入顶层 |
| 搜索、拖动 | `GmUI.debounce`、`controls.js` | VueUse useDebounceFn 与 useDraggable |
| 右键菜单、复制 | `GmUI.openMenu`、`GmUI.copyText` | Vben Popover、PopoverAnchor 和 Reka PopoverContent，Clipboard 和本地 HTTP 复制回退 |

旧脚本早于 Vue 入口运行。`GmUI.widget` 按挂载节点保留启动前的最后一份参数，入口加载后交给 Vue 渲染。移除动态控件时调用 `GmUI.widget(null, host)`。不要在页面里另起 Vue 应用。只读资料缓存不能用来代替提交时的角色身份、库存版本及并发校验。

### 组装业务表格

静态页在原列表容器中写入 `<gm-grid class="gm-grid" data-headings="角色|等级|操作" data-cards></gm-grid>`。动态页写法如下。仅传本页数据，序号列由 VXE 提供，跨页起点由分页器或表格上的 `--gm-row-offset` 指定。窄屏可用 `data-cards`，列宽可用 `data-widths="48|auto|80|140"`（包含序号列）。表头改变用 `GmUI.setHeaders`。表格从文档中移除后自动卸载。

```js
const grid = GmUI.grid(["角色", "等级", "操作"]);
grid.dataset.cards = "";
host.append(grid);
GmUI.setRows(grid, page.map(role => ({
  dataset: { characterId: role.id },
  cells: [role.name, role.level, GmUI.button("查看", () => inspect(role))]
})), "暂无角色");
```

## 调试与发布

本服模式由 PageFrame.vue 把原有 #content 整体放进官方 Page 与 Card，首页仍由 Workbench 渲染。顶栏展示角色或管理范围，页面内的发送对象与确认框仍由各业务模块决定。角色成长的 11 个动作全部直接展开；发送页与装备弹窗共用「优先入包」勾选，勾选时先入包、确认容量不足后自动改邮件，未决请求按原请求号续发。存档副本沿用独立的工作区和提交路径。

| 源码 | 对应样式 | 范围 |
| --- | --- | --- |
| PageFrame.vue、usePanels.js、controls.js | vben-pages.css | 功能页容器、对象标识、按页装配命令 |
| GmGrid.vue | vben-grids.css | VXE Grid、序号、业务单元格、窄屏布局、按需展开 |
| GmModal.vue、GmConfirm.vue、GmMenu.vue | 组件内样式、vben-data.css | 对话框、抽屉、确认、输入和菜单 |
| js/gm-components.js、PageSections.vue | vben-components.css、vben-rows.css | 全部 28 页的布局与范围定义、目录、分栏、表格、状态、分页、侧抽屉和常驻子页 |
| js/account-manager.js、js/guild-hall.js、js/save-values.js | vben-accounts.css、vben-guild.css、vben-settings.css | 可搜索的目录与选中项编辑区 |
| Lists.vue | vben-lists.css | 邮件、任务、市场、副本规则、道具查询和账号管理 |
| Dispatch.vue、js/send-composer.js | vben-dispatch.css、batch.css | 物品表与清单操作、共用数量和属性弹窗、自定义 ID、右键快捷操作 |
| Characters.vue | vben-characters.css、vben-options.css | 词条、试衣间、仓库、未央、佣兵、婚姻、攻坚与周常、会员契约 |
| App.vue、gm-layout.js、targets.js | vben-data.css | 账号与角色常驻栏、职业头像、窄屏抽屉 |
| Settings.vue | vben-settings.css、vben-events.css、vben-gifts.css、vben-admin-tools.css | 存档、活动、公会、掉落、赠送、通关、内辅、频道、热更新、拍卖行机器人、拾取播报和自循环商店 |

页面注册在 `GmUI.pages`。每个入口声明 `view`，全服页再设置 `scope`，供页面框架、侧栏和无角色时的页面可见性共同使用。带分类的表单和报表用 `PageSections` 保留原始节点。仅活动面板在窄屏时观察表头和新增行，切页后解除观察。常规分页与自适应容量列表共用 `GmUI.pager`，跨页序号通过 `--gm-row-offset` 继承。

物品发送和自定义 ID 使用工具栏的发送对象。右键菜单从 GmTarget 读取第一位在线角色与当前选中角色，每个目标各有 1、10、100、1000 四行快捷发送按钮。快捷操作向现有发放函数传入本次单人目标，使用工具栏入包选择。读取模板或背包版本后重新校验身份，按实际可发数量生成请求与回执。原有装备配置、特殊栏位、群发确认、容量不足后的处理和回执继续由各自的业务控制器校验。

列表在原生导航事件内测量页高，外层样式必须与可见面板同步。带有原生表单的 Vben Tabs 要保留节点，避免切换标签时清除输入或解除业务脚本的事件绑定。仅将纯 Vue 控件放在 .vb-ui 内，避免清除游戏专用的图集和布局规则。

执行 `node Tool/Test-GmModal.cjs` 验证嵌套弹窗、键盘、菜单、焦点恢复与详情表格。执行 `node Tool/Test-GmComplete.cjs --layouts` 在 320、390 和 1440 像素宽度下检查 28 页及设置子标签。可用 `GM_TEST_WEBROOT=dist/Server/GmWeb` 指向已打包目录。该命令拦截所有请求，用模拟数据检查布局和导航，无需启动游戏服。

- App.vue 负责导航、收藏、主题、页签和工具菜单。js/workbench.js 提供分组及中文别名，js/work-tabs.js 恢复已有收藏和页签。工作台用 CSS 的 revert-layer 隔离旧版标签规则，优先使用官方主题。js/overview.js 负责独立背包入口和返回。独立业务样式位于 Server/GmWeb/css/vben-*.css，vben-admin.css 由 Vite 生成。
- 已装 Playwright 的开发环境可在 S9A1 下设置 `$env:GM_TEST_BROWSER_CHANNEL='msedge'`，运行 `node Tool/Test-GmTabs.cjs`、`node Tool/Test-GmComplete.cjs`、`node Tool/Test-GmWorkspace.cjs`。测试用模拟接口。
- 归档发布沿用现有打包流程。只更新本机正在运行的 GM 时，先将 Server/GmWeb 内的静态文件同步到 dist/Server/GmWeb，再运行 `./Tool/Pack-GmWeb.ps1 -WebRoot dist/Server/GmWeb`。此命令会改写入口和生成带内容哈希的资源包，只能用于发布目录。
