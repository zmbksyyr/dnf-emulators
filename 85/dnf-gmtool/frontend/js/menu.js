/**
 * 页面登记表。id = 页面组件名去掉 "page-" 前缀（openPage(id) 用它跳转）。
 * needsPicker：这个页面操作「当前角色/账号」，跳转时左栏要定位到目标角色。
 */
window.GM_MENU = [
  { id: "login", title: "连接管理" },
  { id: "launcher", title: "登录器" },
  { id: "account", title: "账号管理", needsPicker: true },
  { id: "item-search", title: "全服搜索" },
  { id: "quest", title: "任务管理", needsPicker: true },
  { id: "misc", title: "其它", needsPicker: true },
  { id: "backup", title: "数据库备份" },
  { id: "char-backup", title: "角色备份还原", needsPicker: true },
  { id: "pvf-cache", title: "PVF" },
  { id: "event", title: "活动管理" },
  { id: "welfare", title: "在线福利" },
  { id: "server", title: "服务器" },
  { id: "crash", title: "炸角色管理", needsPicker: true },
  { id: "about", title: "关于" },
];

window.GM_MENU_MAP = Object.fromEntries(window.GM_MENU.map((item) => [item.id, item]));

/**
 * 经典布局的主页签（一排平铺）。
 * page = 实际渲染的页面（对应 GM_MENU 的 id），inner = 账号页内部子面板。
 * group 用来在「角色相关」和「全服工具」之间留空隙。
 */
window.GM_TABS = [
  { key: "backpack", title: "背包", page: "account", inner: "backpack", group: "char" },
  { key: "mail", title: "发送邮件", page: "account", inner: "mail", group: "char" },
  { key: "batch-mail", title: "批量邮件", page: "account", inner: "batch-mail", group: "char" },
  { key: "mail-log", title: "邮件记录", page: "account", inner: "mail-log", group: "char" },
  { key: "quest", title: "任务", page: "quest", group: "char" },
  { key: "misc", title: "其它", page: "misc", group: "char" },
  { key: "char-backup", title: "角色备份", page: "char-backup", group: "char" },
  { key: "crash", title: "炸角色", page: "crash", group: "char", danger: true },

  { key: "item-search", title: "全服搜索", page: "item-search", group: "server" },
  { key: "backup", title: "数据库备份", page: "backup", group: "server" },
  { key: "event", title: "活动", page: "event", group: "server" },
  { key: "welfare", title: "在线福利", page: "welfare", group: "server" },
  { key: "server", title: "服务器", page: "server", group: "server" },
  { key: "launcher", title: "登录器", page: "launcher", group: "server" },
  { key: "pvf-cache", title: "PVF", page: "pvf-cache", group: "server" },
];

/** 不常驻页签栏、只在被打开时临时出现的页面。 */
window.GM_EXTRA_TABS = [
  { key: "login", title: "连接管理", page: "login", group: "extra" },
  { key: "about", title: "关于", page: "about", group: "extra" },
];
