/**
 * 根组件：经典布局外壳的全局状态（当前角色、页签、主题、缩放、登录器配置）。
 * 底部日志在 shell.js 的 <log-panel>（单独组件，新日志不触发整个外壳重绘）。
 * 公共组件在 ui.js（GmUI），页面共用函数在 util.js（gmUtil / gmItem），清单见 共用函数.md。
 */
const { createApp, reactive, computed, onMounted, onBeforeUnmount, ref, nextTick } = Vue;

const ZOOM_MIN = 0.7;
const ZOOM_MAX = 1.3;
const ZOOM_STEP = 0.1;
const ZOOM_KEY = "gm-zoom";
const THEME_KEY = "gm-theme-v2";

const app = createApp({
  setup() {
    const U = window.gmUtil;
    const workArea = ref(null);
    const shellRoot = ref(null);
    const pickerRef = ref(null);
    const state = reactive({
      activeId: "account",
      activeTab: "mail",
      current: U.emptyCurrent(),
      currentRow: null,
      pageFocus: {},
      pickerChars: null,
      theme: (function () { try { return localStorage.getItem(THEME_KEY) === "dark" ? "dark" : "light"; } catch (_e) { return "light"; } })(),
      zoom: 1,
      topmost: false,
      info: {
        name: "老唐GMTool",
        author: "很大丶1184582324",
        version: "",
        db_connected: false,
        pvf_loaded: false,
      },
      launcherSyncSeq: 0,
      launcher: {
        loading: false,
        server_address: "",
        client_dir: "",
        client_path: "",
        pvf_source_path: "",
        pvf_dir: "",
        pvf_history: [],
        pvf_dir_history: [],
        account: "",
        password: "",
        uid: "",
        remember_password: true,
        kill_dnf: false,
        copy_pvf: false,
        fixed_token: "",
        token_mode: "public",
        public_key: "",
        private_key: "",
        config_dir: "",
        give_cera: false,
        give_cera_point: false,
        give_avatar_coin: false,
      },
    });

    /* ---------- 页签 ---------- */

    const tabs = computed(() => {
      const list = window.GM_TABS.slice();
      const extra = window.GM_EXTRA_TABS.find((t) => t.key === state.activeTab);
      if (extra) list.push(extra);
      return list;
    });
    const activeTabItem = computed(() => tabs.value.find((t) => t.key === state.activeTab) || window.GM_TABS[0]);
    const accountInner = computed(() => (activeTabItem.value.page === "account" ? activeTabItem.value.inner : null));
    const activePage = computed(() => "page-" + state.activeId);
    // 跳转目标就是当前角色时不用让左栏重新搜一遍（否则列表会闪、滚动位置丢失）
    const pickerFocus = computed(() => {
      const item = window.GM_MENU_MAP[state.activeId];
      if (!item || !item.needsPicker) return null;
      const focus = state.pageFocus[state.activeId] || null;
      if (focus && focus.cno && state.current.cno && Number(focus.cno) === Number(state.current.cno)) return null;
      return focus;
    });

    /** 按「页面 id」跳转（focus = 跳过去后要定位的目标）；账号页按 focus.innerTab 落到 背包 / 发送邮件 / …。 */
    function openPage(id, focus) {
      if (!window.GM_MENU_MAP[id]) return;
      if (focus && typeof focus === "object") state.pageFocus[id] = focus;
      else delete state.pageFocus[id];
      if (id === "account") {
        state.activeTab = (focus && focus.innerTab) || (activeTabItem.value.page === "account" ? activeTabItem.value.inner : "mail");
      } else {
        state.activeTab = id;
      }
      state.activeId = id;
    }

    function selectTab(tab) {
      if (!tab) return;
      state.activeTab = tab.key;
      state.activeId = tab.page;
    }

    function onInnerChanged(inner) {
      if (state.activeId === "account" && inner) state.activeTab = inner;
    }

    function clearPageFocus(id) {
      if (id) delete state.pageFocus[id];
    }

    /* ---------- 主题 / 缩放 / 置顶 ---------- */

    function applyTheme(theme) {
      const next = theme === "dark" ? "dark" : "light";
      state.theme = next;
      const root = document.documentElement;
      root.setAttribute("data-theme", next);
      root.className = "theme-" + next;
      // 颜色变量写在 css/minimal.css 里（Miniblink 不认 JS 设的 CSS 变量）。
      try { localStorage.setItem(THEME_KEY, next); } catch (_e) { /* ignore */ }
      nextTick(forceRestyle);
    }

    /**
     * Blink 60 切主题时，屏幕上已有元素的 var() 颜色只会部分重算（白底配浅字）。
     * 把所有样式表停用再启用一次，强制整页重新计算样式。
     */
    function forceRestyle() {
      const links = Array.prototype.slice.call(document.querySelectorAll('link[rel="stylesheet"]'));
      links.forEach((l) => { l.disabled = true; });
      void document.body.offsetHeight;
      links.forEach((l) => { l.disabled = false; });
      void document.body.offsetHeight;
    }

    function toggleTheme() {
      applyTheme(state.theme === "light" ? "dark" : "light");
    }

    const zoomText = computed(() => Math.round(state.zoom * 100) + "%");

    function setZoom(value) {
      const num = Number(value);
      if (!isFinite(num)) return;
      const clamped = Math.max(ZOOM_MIN, Math.min(ZOOM_MAX, num));
      const fixed = Number((Math.round(clamped / ZOOM_STEP) * ZOOM_STEP).toFixed(1));
      state.zoom = fixed;
      document.body.style.zoom = String(fixed);
      try { localStorage.setItem(ZOOM_KEY, JSON.stringify(fixed)); } catch (_e) { /* ignore */ }
      window.dispatchEvent(new Event("resize")); // 让表格 / 日志按新尺寸重算
    }

    function loadZoom() {
      try {
        const num = JSON.parse(localStorage.getItem(ZOOM_KEY));
        if (typeof num === "number" && isFinite(num) && num >= ZOOM_MIN && num <= ZOOM_MAX && num !== 1) setZoom(num);
      } catch (_e) { /* 非法值忽略 */ }
    }

    function onZoomKey(event) {
      if (!event.ctrlKey) return;
      if (event.key === "=" || event.key === "+") {
        event.preventDefault();
        setZoom(state.zoom + ZOOM_STEP);
      } else if (event.key === "-") {
        event.preventDefault();
        setZoom(state.zoom - ZOOM_STEP);
      } else if (event.key === "0") {
        event.preventDefault();
        setZoom(1);
      }
    }

    async function loadTopMost() {
      try {
        const data = await window.gmApi.call("window_get_topmost");
        state.topmost = !!(data && data.topmost);
      } catch (_err) { /* ignore */ }
    }

    async function toggleTopMost() {
      try {
        const data = await window.gmApi.call("window_set_topmost", !state.topmost);
        state.topmost = !!(data && data.topmost);
        U.toast("success", (data && data.message) || (state.topmost ? "已置顶全部窗口" : "已取消全部窗口置顶"));
      } catch (err) {
        U.toast("error", U.errText(err));
      }
    }

    /* ---------- 当前角色 / 账号 ---------- */

    function currentCharRow() {
      const cur = state.current;
      if (!cur || !cur.cno) return null;
      return Object.assign({}, state.currentRow || {}, { cno: cur.cno, uid: cur.uid, name: cur.name, account: cur.account });
    }

    function openCharMenu(event) {
      const row = currentCharRow();
      if (row && pickerRef.value) pickerRef.value.openCharMenuAt(event, row);
    }

    function loginCurrent() {
      const row = currentCharRow() || (state.current.uid ? { uid: state.current.uid, account: state.current.account } : null);
      if (row && pickerRef.value) pickerRef.value.loginRow(row);
    }

    async function onSelectChar(row) {
      if (!row) return;
      state.current = U.fromChar(row);
      state.currentRow = Object.assign({}, row);
      if (state.current.uid) state.launcher.uid = String(state.current.uid);
      if (state.current.account) state.launcher.account = String(state.current.account);
      syncLauncherAccount();
      try {
        await window.gmApi.call("select_character", row.cno, row.uid, row.name, row.account || "");
      } catch (_err) { /* keep local selection */ }
      U.log("当前角色 " + U.formatChar(row), "info", "账号");
    }

    async function onSelectAccount(row) {
      if (!row) return;
      state.current = U.applyAccount(state.current, row);
      if (!state.current.cno) state.currentRow = null;
      if (row.uid) state.launcher.uid = String(row.uid);
      if (row.name) state.launcher.account = String(row.name);
      syncLauncherAccount();
      try {
        await window.gmApi.call("select_account", row.uid, row.name || "");
      } catch (_err) { /* keep local selection */ }
      U.log("当前账号 " + U.formatAccount(row), "info", "账号");
    }

    function onPickerCharsLoaded(payload) {
      if (payload) state.pickerChars = Object.assign({ _ts: Date.now() }, payload);
    }

    function onPickerFocusDone() {
      /* 定位参数由当前功能页的 @focus-used 消费清空 */
    }

    /* ---------- 数据库 / PVF ---------- */

    function onDbConnected() {
      state.info.db_connected = true;
      loadLauncherSettings();
      openPage("account");
    }

    function onDbDisconnected() {
      state.info.db_connected = false;
      state.current = U.emptyCurrent();
      state.currentRow = null;
    }

    function onPvfChanged(payload) {
      if (payload) state.info.pvf_loaded = !!payload.loaded;
    }

    async function tryAutoLogin(form) {
      if (!form || form.connected || !form.auto_login) return;
      const host = String(form.host || "").trim();
      if (!host) return;
      try {
        await window.gmApi.call("connect_db", host, Number(form.port || 3306), String(form.user || "").trim(), String(form.password || ""), true);
        state.info.db_connected = true;
        openPage("account");
      } catch (err) {
        state.info.db_connected = false;
        U.log("自动登录失败：" + U.errText(err), "warn", "数据库");
      }
    }

    // 启动 / 登录器改了配置或复制了 PVF 时调：跟随登录器的 PVF 没变就直接用缓存，变了后台增量更新
    let pvfWatchTimer = null;
    async function tryAutoPvf() {
      try {
        const data = await window.gmApi.call("auto_load_pvf_cache");
        const src = data && data.follow && data.source_reason ? data.source_reason : "";
        if (data && data.pvf_loaded) {
          state.info.pvf_loaded = true;
          if (!data.already && !data.importing) {
            U.log((src ? "已加载" + src + "「" : "已自动应用记忆缓存「") + (data.name || "未命名") + "」", "success", "PVF");
            if (window.gmItem) window.gmItem.clearIcons();
          }
        } else if (data && data.message && !data.skipped && !data.importing) {
          U.log("记忆缓存未加载：" + data.message, "warn", "PVF");
        }
        if (data && data.importing) {
          U.log(data.message || "PVF 正在后台解析", "info", "PVF");
          watchPvfImport();
        }
      } catch (err) {
        U.log("记忆缓存未加载：" + U.errText(err), "warn", "PVF");
      }
    }

    /** 后台解析（增量）完成后提示一次，并刷新贴图 / 品级缓存。 */
    function watchPvfImport() {
      if (pvfWatchTimer) return;
      const tick = async () => {
        let st = null;
        try {
          st = await window.gmApi.call("import_pvf_status");
        } catch (_err) {
          /* 下次再试 */
        }
        if (st && st.running) {
          pvfWatchTimer = setTimeout(tick, 600);
          return;
        }
        pvfWatchTimer = null;
        if (st && st.state === "done") {
          state.info.pvf_loaded = true;
          U.log(st.message || "PVF 已更新", "success", "PVF");
          if (window.gmItem) {
            window.gmItem.clearIcons();
            if (window.gmItem.emptyRarityCache) window.gmItem.emptyRarityCache();
          }
        } else if (st && st.error) {
          U.log("PVF 后台解析失败：" + st.error, "warn", "PVF");
        }
      };
      pvfWatchTimer = setTimeout(tick, 600);
    }

    /** 贴图索引在后台建：建好后清一次图标缓存，让启动时没取到的图标重新取。 */
    async function watchIconIndex() {
      for (let i = 0; i < 120; i++) {
        let st = null;
        try {
          st = await window.gmApi.call("get_imagepacks_status");
        } catch (_err) {
          return;
        }
        if (!st || !st.indexing) {
          if (st && st.ready && i > 0 && window.gmItem) window.gmItem.clearIcons();
          return;
        }
        await new Promise((r) => setTimeout(r, 500));
      }
    }

    /* ---------- 登录器配置（和悬浮登录器共用一份） ---------- */

    function launcherPayload() {
      const src = state.launcher;
      return {
        _from: window.__MB_PREFIX__ || "mb_",
        server_address: src.server_address,
        client_dir: src.client_dir,
        client_path: src.client_path,
        pvf_source_path: src.pvf_source_path,
        pvf_dir: src.pvf_dir,
        account: src.account,
        password: src.password,
        uid: src.uid,
        remember_password: !!src.remember_password,
        kill_dnf: !!src.kill_dnf,
        copy_pvf: !!src.copy_pvf,
        fixed_token: src.fixed_token,
        token_mode: src.token_mode || "public",
        public_key: src.public_key,
        private_key: src.private_key,
        config_dir: src.config_dir,
        give_cera: !!src.give_cera,
        give_cera_point: !!src.give_cera_point,
        give_avatar_coin: !!src.give_avatar_coin,
      };
    }

    async function loadLauncherSettings(silent) {
      if (silent !== true) state.launcher.loading = true;
      try {
        const data = await window.gmApi.call("launcher_get_settings");
        Object.assign(state.launcher, data || {});
        if (!state.launcher.account && state.current.account) state.launcher.account = String(state.current.account);
        if (!state.launcher.uid && state.current.uid) state.launcher.uid = String(state.current.uid);
        state.launcherSyncSeq += 1;
      } catch (_err) {
        /* ignore during early boot */
      } finally {
        state.launcher.loading = false;
      }
    }

    async function saveLauncherSettings(silent) {
      try {
        const data = await window.gmApi.call("launcher_save_settings", launcherPayload());
        Object.assign(state.launcher, data || {});
        state.launcherSyncSeq += 1;
        if (!silent) U.toast("success", "登录器配置已保存");
        return true;
      } catch (err) {
        U.toast("error", U.errText(err));
        return false;
      }
    }

    function onLauncherChanged() {
      state.launcherSyncSeq += 1;
    }

    /** 左栏选中的账号同步给悬浮登录器（只改账号 / UID，不动其它设置）。 */
    function syncLauncherAccount() {
      if (!state.launcher.account) return;
      window.gmApi.call("launcher_set_account", {
        account: String(state.launcher.account || ""),
        uid: String(state.launcher.uid || ""),
        _from: window.__MB_PREFIX__ || "mb_",
      }).catch(() => {});
    }

    /** 登录器是单独的悬浮小窗。 */
    async function openLauncher() {
      if (window.gmApi._miniblink()) {
        try {
          await window.gmApi.call("launcher_window", true);
        } catch (err) {
          U.toast("error", U.errText(err));
        }
        return;
      }
      window.open("launcher.html", "gm-launcher", "width=511,height=380");
    }

    /* ---------- 启动 ---------- */

    onMounted(async () => {
      // 悬浮登录器里改了配置 → 主工具跟着刷新
      if (window.gmOn) {
        window.gmOn("launcher", () => {
          loadLauncherSettings(true);
          tryAutoPvf(); // 客户端目录换了 / 刚复制了 PVF：没变化时只比一下大小和时间，很快
        });
      }
      window.addEventListener("keydown", onZoomKey);
      loadZoom(); // 主题已由 index.html 头部脚本在渲染前设好
      U.log("界面已就绪", "info");
      await window.gmApi.ready();
      loadTopMost();
      try {
        const info = await window.gmApi.call("get_app_info");
        Object.assign(state.info, info || {});
        if (info && info.current) Object.assign(state.current, info.current);
      } catch (_err) { /* ignore */ }
      try {
        const pvfTask = tryAutoPvf();
        watchIconIndex();
        const form = await window.gmApi.call("get_db_form");
        state.info.db_connected = !!(form && form.connected);
        await Promise.all([tryAutoLogin(form), pvfTask]);
        await loadLauncherSettings();
      } catch (err) {
        U.log(U.errText(err), "warn");
      }
    });

    onBeforeUnmount(() => {
      window.removeEventListener("keydown", onZoomKey);
    });

    return {
      state,
      tabs,
      accountInner,
      activePage,
      pickerFocus,
      pickerRef,
      workArea,
      shellRoot,
      zoomText,
      selectTab,
      onInnerChanged,
      openPage,
      clearPageFocus,
      openCharMenu,
      loginCurrent,
      toggleTheme,
      setZoom,
      toggleTopMost,
      openLauncher,
      onLauncherChanged,
      loadLauncherSettings,
      saveLauncherSettings,
      onPickerCharsLoaded,
      onPickerFocusDone,
      onDbConnected,
      onDbDisconnected,
      onSelectChar,
      onSelectAccount,
      onPvfChanged,
    };
  },
});

Object.keys(window.GM_PAGE_COMPONENTS).forEach((name) => app.component(name, window.GM_PAGE_COMPONENTS[name]));
app.component("account-picker", window.AccountPicker);
app.component("conn-bar", window.ConnBar);
app.component("char-bar", window.CharBar);
app.component("log-panel", window.LogPanel);
app.component("item-name", window.ItemName);
app.component("item-icon", window.ItemIcon);
app.component("item-searcher", window.ItemSearcher);

app.mixin({
  methods: {
    itemRowClass: window.gmItem.rowClass,
    itemRowClassWith: window.gmItem.mergeRowClass,
  },
});

window.GmUI.install(app); // 公共组件：gm-table / gm-dialog / v-loading（ui.js）
app.mount("#app");

if (window.__gmDiag && typeof window.__gmDiag.markRendered === "function") {
  window.__gmDiag.markRendered();
}
