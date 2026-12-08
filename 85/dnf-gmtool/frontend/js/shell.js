/**
 * 经典布局外壳组件：
 *  - <conn-bar>   第一行数据库连接栏（111 风格常驻一行；连上后收成一行摘要，可展开）
 *  - <char-bar>   页签上方的「当前角色」条，原右键功能做成看得见的按钮
 *  - <log-panel>  底部整行操作日志（可收起、拖动调高；后端日志 log_poll 轮询 + 前端 gmUtil.log）
 */
(function () {
  const U = window.gmUtil;

  window.ConnBar = {
    name: "conn-bar",
    props: ["info"],
    emits: ["db-connected", "db-disconnected", "open"],
    data() {
      return {
        form: { host: "", port: 3306, user: "", password: "", remember: true, auto_login: false },
        connections: [],
        connId: "",
        connecting: false,
        expanded: false,
        // 打码：IP / 端口 / 用户 / 密码全部显示成圆点（截图、录屏时用）；默认明文。记在本机 localStorage
        mask: (function () { try { return localStorage.getItem("gm-conn-mask") === "1"; } catch (_e) { return false; } })(),
      };
    },
    computed: {
      connected() {
        return !!(this.info && this.info.db_connected);
      },
      compact() {
        return this.connected && !this.expanded;
      },
      currentConnName() {
        const host = String(this.form.host || "").trim().toLowerCase();
        const hit = this.connections.find((c) =>
          String(c.host || "").trim().toLowerCase() === host && Number(c.port || 3306) === Number(this.form.port || 3306)
        );
        // 连接名就是 IP 时不再重复显示
        return hit && hit.name && String(hit.name).trim().toLowerCase() !== host ? hit.name : "";
      },
    },
    watch: {
      mask(val) {
        try { localStorage.setItem("gm-conn-mask", val ? "1" : "0"); } catch (_e) { /* 无痕环境 */ }
      },
      "info.db_connected"(val) {
        if (val) {
          this.expanded = false;
          this.loadForm();
        }
      },
    },
    mounted() {
      this.loadForm();
    },
    methods: {
      async loadForm() {
        try {
          const form = await window.gmApi.call("get_db_form");
          this.form.host = form.host || "";
          this.form.port = form.port || 3306;
          this.form.user = form.user || "";
          this.form.password = form.password || "";
          this.form.remember = form.remember !== false;
          this.form.auto_login = !!form.auto_login;
          this.connections = Array.isArray(form.connections) ? form.connections : [];
        } catch (_err) {
          /* 启动早期桥未就绪时忽略，连上后会再读一次 */
        }
      },
      pickConn() {
        const row = this.connections.find((c) => c.id === this.connId);
        if (!row) return;
        this.form.host = row.host || "";
        this.form.port = row.port || 3306;
        this.form.user = row.user || "";
        this.form.password = row.password || "";
      },
      async connect() {
        if (this.connecting) return;
        const host = String(this.form.host || "").trim();
        if (!host) {
          U.toast("warning", "请填写数据库 IP");
          return;
        }
        if (this.connected) {
          const ok = await U.confirm("当前已连接数据库，断开并连接到 " + host + "？", "切换数据库");
          if (!ok) return;
          await this.disconnect(true);
        }
        this.connecting = true;
        try {
          const result = await window.gmApi.call(
            "connect_db",
            host,
            Number(this.form.port || 3306),
            String(this.form.user || "").trim(),
            String(this.form.password || ""),
            !!(this.form.remember || this.form.auto_login)
          );
          this.info.db_connected = true;
          U.toast("success", (result && result.fallback && result.message) || "数据库连接成功");
          if (this.form.auto_login) {
            try { await window.gmApi.call("set_db_auto_login", true); } catch (_e) { /* ignore */ }
          }
          this.$emit("db-connected");
        } catch (err) {
          this.info.db_connected = false;
          U.toast("error", U.errText(err));
        } finally {
          this.connecting = false;
        }
      },
      async disconnect(silent) {
        try {
          await window.gmApi.call("disconnect_db");
          this.info.db_connected = false;
          this.$emit("db-disconnected");
          if (!silent) U.toast("success", "数据库已断开");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async toggleAutoLogin() {
        if (this.form.auto_login) this.form.remember = true;
        try {
          await window.gmApi.call("set_db_auto_login", !!this.form.auto_login);
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
    },
    template: `
      <div class="cb-row">
        <template v-if="compact">
          <span class="dot on"></span>
          <span class="cb-summary" :title="mask ? '' : (form.user + '@' + form.host + ':' + form.port)">
            <b v-if="currentConnName && !mask">{{ currentConnName }}</b>
            <span>{{ mask ? '******' : (form.host + ':' + form.port) }}</span>
            <span class="cb-dim">{{ mask ? '***' : form.user }}</span>
          </span>
          <button class="tbtn" type="button" @click="expanded = true">切换</button>
          <button class="tbtn" type="button" @click="disconnect(false)">断开</button>
        </template>
        <template v-else>
          <select class="cin cb-hist" v-model="connId" @change="pickConn">
            <option value="">历史连接</option>
            <option v-for="(c, ci) in connections" :key="c.id" :value="c.id">{{ mask ? ('连接 ' + (ci + 1)) : ((c.name ? c.name + '  ' : '') + c.host + ':' + (c.port || 3306)) }}</option>
          </select>
          <input class="cin" style="width:120px" :type="mask ? 'password' : 'text'" v-model="form.host" @keydown.enter="connect" placeholder="IP">
          <input class="cin" style="width:52px" :type="mask ? 'password' : 'text'" v-model="form.port" @keydown.enter="connect" placeholder="端口">
          <input class="cin" style="width:76px" :type="mask ? 'password' : 'text'" v-model="form.user" @keydown.enter="connect" placeholder="用户">
          <input class="cin" style="width:92px" :type="mask ? 'password' : 'text'" v-model="form.password" @keydown.enter="connect" placeholder="密码">
          <label class="cb-chk"><input type="checkbox" v-model="form.remember">记住</label>
          <label class="cb-chk"><input type="checkbox" v-model="form.auto_login" @change="toggleAutoLogin">自动</label>
          <button class="cbtn primary" type="button" :disabled="connecting" @click="connect">{{ connecting ? '连接中' : '连接' }}</button>
          <button v-if="connected" class="tbtn" type="button" @click="disconnect(false)">断开</button>
          <button v-if="connected" class="tbtn" type="button" @click="expanded = false">收起</button>
        </template>
        <label class="cb-chk" title="勾上后 IP、端口、账号、密码全部打码（截图 / 录屏时用）"><input type="checkbox" v-model="mask">打码</label>
        <button class="tbtn" type="button" @click="$emit('open', 'login')">连接管理</button>

        <span class="cb-spacer"></span>

        <button class="tbtn" type="button" @click="$emit('open', 'pvf-cache')"><span class="dot" :class="info.pvf_loaded ? 'on' : 'warn'"></span>PVF</button>
        <button class="tbtn" type="button" @click="$root.openLauncher">悬浮登录器</button>
        <button class="tbtn" type="button" :class="{ on: $root.state.topmost }" @click="$root.toggleTopMost">置顶</button>
        <button class="tbtn" type="button" @click="$root.toggleTheme">{{ $root.state.theme === 'light' ? '深色' : '浅色' }}</button>
        <span class="cb-zoom">
          <button class="tbtn" type="button" @click="$root.setZoom($root.state.zoom - 0.1)">-</button>
          <button class="tbtn" type="button" @click="$root.setZoom(1)">{{ $root.zoomText }}</button>
          <button class="tbtn" type="button" @click="$root.setZoom($root.state.zoom + 0.1)">+</button>
        </span>
        <button class="tbtn" type="button" @click="$emit('open', 'about')">关于</button>
      </div>
    `,
  };

  window.CharBar = {
    name: "char-bar",
    props: ["current", "row", "info"],
    emits: ["menu", "login", "open"],
    computed: {
      hasChar() {
        return !!(this.current && this.current.cno);
      },
    },
    template: `
      <div class="char-bar" :class="{ empty: !hasChar && !current.uid }">
        <template v-if="hasChar">
          <b class="chb-name">{{ current.name || current.cno }}</b>
          <span class="chb-kv"><i>CID</i>{{ current.cno }}</span>
          <span class="chb-kv" v-if="row && row.job_name">{{ row.job_name }}</span>
          <span class="chb-kv" v-if="row && row.lev"><i>Lv</i>{{ row.lev }}</span>
          <span class="chb-kv"><i>账号</i>{{ current.account || current.uid }}</span>
          <span class="chb-kv" v-if="current.uid"><i>UID</i>{{ current.uid }}</span>
          <span v-if="row && row.online" class="chb-tag on">在线</span>
        </template>
        <template v-else-if="current.uid">
          <b class="chb-name">{{ current.account || current.uid }}</b>
          <span class="chb-kv"><i>UID</i>{{ current.uid }}</span>
        </template>
        <span class="chb-spacer"></span>
        <template v-if="hasChar">
          <button class="tbtn" type="button" @click.stop="$emit('menu', $event)">操作</button>
          <button class="tbtn" type="button" @click="$emit('open', 'char-backup')">备份</button>
          <button class="cbtn primary" type="button" @click="$emit('login')">登录</button>
        </template>
      </div>
    `,
  };

  const LOG_MIN = 80;
  const LOG_MAX = 320;
  const LOG_DEFAULT = 140;
  const LOG_KEEP = 250; // 界面最多留多少行
  const LOG_POLL_MS = 2500;
  const LOG_HEIGHT_KEY = "gm-log-height-v1";
  const LOG_COLLAPSED_KEY = "gm-log-collapsed-v4";

  function readPref(key) {
    try { return localStorage.getItem(key); } catch (_e) { return null; }
  }
  function writePref(key, value) {
    try { localStorage.setItem(key, value); } catch (_e) { /* ignore */ }
  }

  /** 底部操作日志。单独一个组件：新日志只重绘这里，不牵动整个外壳。 */
  window.LogPanel = {
    name: "log-panel",
    data() {
      const h = Number(readPref(LOG_HEIGHT_KEY));
      return {
        logs: [],
        since: 0,
        collapsed: readPref(LOG_COLLAPSED_KEY) === "1",
        height: isFinite(h) && h > 0 ? Math.max(LOG_MIN, Math.min(LOG_MAX, h)) : LOG_DEFAULT,
        maxH: LOG_MAX,
      };
    },
    computed: {
      latest() {
        return this.logs.length ? this.logs[this.logs.length - 1] : null;
      },
      boxStyle() {
        const h = Math.max(Math.min(LOG_MIN, this.maxH), Math.min(this.maxH, this.height)) + "px";
        return { flexBasis: h, height: h };
      },
    },
    created() {
      this._seen = {};
      this._pulling = false;
      this._timer = 0;
    },
    async mounted() {
      U.onLog(this.push);
      window.addEventListener("resize", this.updateMax);
      this.updateMax();
      this.scrollEnd();
      await window.gmApi.ready();
      this._timer = setInterval(this.poll, LOG_POLL_MS);
      this.poll();
    },
    beforeUnmount() {
      window.removeEventListener("resize", this.updateMax);
      if (this._timer) clearInterval(this._timer);
    },
    methods: {
      /** 日志高度上限：外壳高度减去连接栏，工作区至少留 240。 */
      updateMax() {
        const shell = this.$el && this.$el.parentNode;
        const extent = (shell && shell.clientHeight) || 0;
        if (!extent) return;
        this.maxH = Math.max(0, Math.min(LOG_MAX, extent - 30 - Math.min(240, extent * 0.7) - 5));
      },
      push(entry, deferScroll) {
        if (!entry || !entry.text) return;
        const id = entry.id == null ? "A" + Date.now() + "_" + this.logs.length : entry.id;
        if (this._seen[id]) return;
        this._seen[id] = true;
        this.logs.push(Object.freeze({
          id,
          time: entry.time || U.nowStamp(),
          level: entry.level || "info",
          source: entry.source || "",
          text: entry.text,
        }));
        if (this.logs.length > LOG_KEEP) {
          this.logs.splice(0, this.logs.length - LOG_KEEP).forEach((item) => { delete this._seen[item.id]; });
        }
        if (!deferScroll) this.scrollEnd();
      },
      scrollEnd() {
        if (this.collapsed) return;
        this.$nextTick(() => {
          const el = this.$refs.body;
          if (el) el.scrollTop = el.scrollHeight;
        });
      },
      async poll() {
        if (this._pulling || document.hidden) return;
        this._pulling = true;
        try {
          const data = await window.gmApi.call("log_poll", this.since);
          const lines = (data && data.lines) || [];
          for (let i = 0; i < lines.length; i += 1) this.push(lines[i], true);
          if (lines.length) this.scrollEnd();
          if (data && data.next != null) this.since = data.next;
        } catch (_err) {
          /* 轮询失败不打断界面 */
        } finally {
          this._pulling = false;
        }
      },
      async clear() {
        this.logs = [];
        this._seen = {};
        try {
          const data = await window.gmApi.call("log_clear");
          if (data && data.next != null) this.since = data.next;
        } catch (_err) { /* ignore */ }
      },
      async copy() {
        const text = this.logs.map((l) => l.time + (l.source ? " [" + l.source + "]" : "") + " " + l.text).join("\n");
        try {
          await U.copyText(text);
          U.toast("success", "日志已复制");
        } catch (err) {
          U.toast("error", U.errText(err) || "复制失败");
        }
      },
      toggle() {
        this.collapsed = !this.collapsed;
        writePref(LOG_COLLAPSED_KEY, this.collapsed ? "1" : "0");
        this.scrollEnd();
        window.dispatchEvent(new Event("resize"));
      },
      setHeight(value, save) {
        this.height = Math.max(Math.min(LOG_MIN, this.maxH), Math.min(this.maxH, Math.round(value)));
        if (save) writePref(LOG_HEIGHT_KEY, String(this.height));
      },
      startResize(event) {
        if (this.collapsed) return;
        this.updateMax();
        const box = this.$refs.box;
        const zoom = Number(document.body.style.zoom) || 1;
        U.startSplitDrag({
          event,
          axis: "y",
          invert: true,
          min: Math.min(LOG_MIN, this.maxH),
          max: this.maxH,
          startSize: box ? box.getBoundingClientRect().height / zoom : this.height,
          bodyClass: "is-resizing-log",
          onMove: (v) => this.setHeight(v, false),
          onDone: () => this.setHeight(this.height, true),
        });
      },
      resetSize() {
        this.collapsed = false;
        writePref(LOG_COLLAPSED_KEY, "0");
        this.setHeight(LOG_DEFAULT, true);
      },
      onKey(event) {
        const dir = ["ArrowUp", "ArrowDown"].indexOf(event.key);
        if (this.collapsed || dir < 0) return;
        event.preventDefault();
        this.setHeight(this.height + (dir === 0 ? 1 : -1) * (event.shiftKey ? 40 : 10), true);
      },
      shortTime(stamp) {
        const text = String(stamp || "");
        const idx = text.indexOf(" ");
        return idx >= 0 ? text.slice(idx + 1) : text;
      },
    },
    template: `
      <div v-show="!collapsed" class="log-split" role="separator" tabindex="0"
        @mousedown.prevent="startResize" @dblclick.prevent="resetSize" @keydown="onKey"></div>
      <section class="cl-log" :class="{ collapsed }" ref="box" :style="collapsed ? null : boxStyle">
        <header class="cl-log-head" @dblclick="toggle">
          <span class="cl-log-title">日志</span>
          <span class="cl-log-count" v-if="logs.length">{{ logs.length }}</span>
          <span class="cl-log-ticker" v-if="latest" :class="latest.level">
            <template v-if="latest.source">{{ latest.source }}  </template>{{ latest.text }}
          </span>
          <span class="cl-spacer"></span>
          <button class="cl-log-btn" type="button" @click="copy">复制</button>
          <button class="cl-log-btn" type="button" @click="clear">清空</button>
          <button class="cl-log-btn" type="button" @click="toggle">{{ collapsed ? '展开' : '收起' }}</button>
        </header>
        <div class="cl-log-body" ref="body" v-show="!collapsed">
          <div v-for="line in logs" :key="line.id" class="log-line" :class="line.level">
            <span class="log-time" :title="line.time">{{ shortTime(line.time) }}</span>
            <span class="log-src" v-if="line.source">{{ line.source }}</span>
            <span class="log-text">{{ line.text }}</span>
          </div>
        </div>
      </section>
    `,
  };
})();
