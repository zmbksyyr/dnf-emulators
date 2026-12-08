/**
 * 服务器页（类似 FinalShell）：多台服务器、SSH 终端、SFTP 文件管理、tar 压缩上传 / 下载。
 * 后端：ServerService.cs（连接 / 终端）+ ServerService.Files.cs（文件 / 传输），接口见 共用函数.md「Server」。
 */
(function () {
  const U = window.gmUtil;

  function snippetList(text) {
    return String(text || "").split(/\r?\n/).map(function (line) {
      const raw = line.trim();
      if (!raw) return null;
      // 「命令  # 名称」：# 后面是按钮上显示的名字
      const m = raw.match(/^(.*?)\s+#\s*([^#]+)$/);
      const cmd = m ? m[1].trim() : raw;
      const label = m ? m[2].trim() : (raw.length > 26 ? raw.slice(0, 25) + "…" : raw);
      return { cmd: cmd, label: label };
    }).filter(function (x) { return !!x; });
  }

  function remoteJoin(dir, name) {
    if (!dir) return name;
    return dir.charAt(dir.length - 1) === "/" ? dir + name : dir + "/" + name;
  }

  function remoteParent(path) {
    const p = String(path || "").replace(/\/+$/, "");
    const i = p.lastIndexOf("/");
    return i <= 0 ? "/" : p.slice(0, i);
  }

  function shQuote(s) {
    return "'" + String(s || "").replace(/'/g, "'\\''") + "'";
  }

  const emptyForm = function () {
    return {
      id: "", name: "", host: "", port: 22, user: "root", password: "", key_path: "",
      start_cmd: "", stop_cmd: "", home_dir: "", snippets: "",
      connected: false, connected_id: "", connected_label: "", servers: [], active_id: "",
    };
  };

  window.PageServer = {
    name: "page-server",
    mixins: [window.GmUI.ctxMixin],
    props: ["info"],
    data() {
      return {
        loading: false,
        busy: false,
        starting: false,
        uploadingPvf: false,
        sideW: 320,
        tab: "term",
        form: emptyForm(),
        showPwd: false,
        editSnippets: false,
        // 终端
        cmd: "",
        history: [],
        histIdx: -1,
        logText: "",
        partial: "",
        logSince: 0,
        pulling: false,
        // 文件
        cwd: "",
        pathInput: "",
        files: [],
        filesLoading: false,
        selection: [],
        compress: true,
        // 传输
        transfers: [],
        xferBusy: false,
        xferOpen: true,
        // 弹窗
        nameDlg: { visible: false, title: "", label: "", value: "", action: "", row: null },
        editor: { visible: false, path: "", text: "", encoding: "utf-8", bom: false, saving: false, dirty: false },
      };
    },
    computed: {
      statusLabel() {
        if (!this.form.connected) {
          if (this.form.connected_id) return "已连接其它服务器";
          return "未连接";
        }
        if (this.starting) return "已发送启动命令，看终端输出";
        return "已连接";
      },
      snippets() {
        return snippetList(this.form.snippets);
      },
      termView() {
        return this.logText + (this.partial ? (this.logText ? "\n" : "") + this.partial : "");
      },
      crumbs() {
        const parts = String(this.cwd || "").split("/").filter(function (x) { return !!x; });
        const list = [{ name: "/", path: "/" }];
        let acc = "";
        parts.forEach(function (p) {
          acc += "/" + p;
          list.push({ name: p, path: acc });
        });
        return list;
      },
      runningXfer() {
        return this.transfers.filter(function (t) { return t.state === "running"; }).length;
      },
    },
    mounted() {
      this.load();
      this.pullTransfers();
    },
    activated() {
      if (this.form.connected) this.startPoll();
      if (this.xferBusy) this.startXferPoll();
    },
    deactivated() {
      U.stopTimers(this);
    },
    beforeUnmount() {
      U.stopTimers(this);
    },
    methods: {
      formatSize: U.formatSize,

      // ---------- 配置 ----------
      applyForm(data) {
        const f = emptyForm();
        Object.keys(f).forEach(function (k) {
          if (data && data[k] !== undefined && data[k] !== null) f[k] = data[k];
        });
        this.form = f;
      },
      async load() {
        this.loading = true;
        try {
          this.applyForm(await window.gmApi.call("server_get_form"));
          if (this.form.connected) {
            this.startPoll();
            if (!this.cwd) this.loadDir("");
          }
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.loading = false;
        }
      },
      async saveForm() {
        try {
          const data = await window.gmApi.call("server_save_form", this.formPayload());
          // 只同步列表（名称可能变了），输入框内容保持不动
          this.form.servers = (data && data.servers) || this.form.servers;
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      formPayload() {
        const f = this.form;
        return {
          id: f.id, name: f.name, host: f.host, port: Number(f.port || 22), user: f.user, password: f.password,
          key_path: f.key_path, start_cmd: f.start_cmd, stop_cmd: f.stop_cmd, home_dir: f.home_dir, snippets: f.snippets,
        };
      },
      async selectServer(id) {
        if (!id || id === this.form.id) return;
        if (this.form.connected_id) {
          const ok = await U.confirm("切换服务器会断开当前连接，继续？", "切换服务器");
          if (!ok) return;
          await this.disconnect();
        }
        try {
          await this.saveForm();
          this.applyForm(await window.gmApi.call("server_profile_select", id));
          this.cwd = "";
          this.files = [];
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async addServer(copy) {
        try {
          await this.saveForm();
          const init = copy ? Object.assign(this.formPayload(), { name: (this.form.name || this.form.host) + " 副本" }) : null;
          this.applyForm(await window.gmApi.call("server_profile_add", init));
          this.cwd = "";
          this.files = [];
          U.toast("success", copy ? "已复制当前服务器配置" : "已新建服务器，填好地址后点连接");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async removeServer() {
        const ok = await U.confirm("删除服务器配置「" + (this.form.name || this.form.host) + "」？", "删除服务器", "error");
        if (!ok) return;
        try {
          this.applyForm(await window.gmApi.call("server_profile_delete", this.form.id));
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async pickKey() {
        try {
          const data = await window.gmApi.call("server_pick_key");
          if (!data || data.cancelled || !data.path) return;
          this.form.key_path = data.path;
          this.saveForm();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },

      // ---------- 连接 ----------
      async connect() {
        this.busy = true;
        try {
          await window.gmApi.call("server_save_form", this.formPayload());
          const data = await window.gmApi.call(
            "server_connect",
            this.form.host,
            Number(this.form.port || 22),
            this.form.user,
            this.form.password,
            this.form.key_path
          );
          this.applyForm(await window.gmApi.call("server_get_form"));
          this.starting = false;
          U.toast("success", (data && data.message) || "服务器已连接");
          this.startPoll();
          this.loadDir(this.cwd || "");
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.busy = false;
        }
      },
      async disconnect() {
        U.stopTimer(this, "log");
        this.starting = false;
        try {
          await window.gmApi.call("server_disconnect");
          this.form.connected = false;
          this.form.connected_id = "";
          this.form.connected_label = "";
          this.pullLog();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },

      // ---------- 终端 ----------
      startPoll() {
        U.startTimer(this, "log", this.pullLog, 500);
        this.pullLog();
      },
      async pullLog() {
        if (this.pulling) return;
        this.pulling = true;
        try {
          const data = await window.gmApi.call("server_poll_log", this.logSince);
          if (data && data.reset) this.logText = "";
          const lines = (data && data.lines) || [];
          const changed = lines.length > 0 || (data && data.partial !== this.partial);
          if (lines.length) {
            let text = (this.logText ? this.logText + "\n" : "") + lines.join("\n");
            // 前端只留最近 3000 行，textarea 太大会卡
            if (text.length > 400000) {
              const parts = text.split("\n");
              if (parts.length > 3000) text = parts.slice(-3000).join("\n");
            }
            this.logText = text;
          }
          if (data) {
            this.partial = data.partial || "";
            if (data.next != null) this.logSince = data.next;
            this.starting = !!data.starting;
            if (data.connected === false && this.form.connected) {
              this.form.connected = false;
              this.form.connected_id = "";
              U.stopTimer(this, "log");
            }
          }
          if (changed) this.$nextTick(this.scrollLog);
        } catch (err) {
          /* 轮询失败不打断页面 */
        } finally {
          this.pulling = false;
        }
      },
      scrollLog() {
        const el = this.$refs.logBox;
        if (!el) return;
        // 用户往上翻看历史时不强行拉到底
        if (el.scrollHeight - el.scrollTop - el.clientHeight < 120 || !this._userScrolled) el.scrollTop = el.scrollHeight;
      },
      onLogScroll() {
        const el = this.$refs.logBox;
        if (el) this._userScrolled = el.scrollHeight - el.scrollTop - el.clientHeight > 120;
      },
      requireConn() {
        if (this.form.connected) return true;
        U.toast("warning", "请先连接服务器");
        return false;
      },
      async send(command) {
        if (!this.requireConn()) return;
        const c = String(command == null ? this.cmd : command);
        if (command == null) {
          if (c.trim() && this.history[this.history.length - 1] !== c) this.history.push(c);
          if (this.history.length > 100) this.history.shift();
          this.histIdx = -1;
          this.cmd = "";
        }
        this._userScrolled = false;
        try {
          if (c.trim()) await window.gmApi.call("server_run_cmd", c);
          else await window.gmApi.call("server_send_key", "enter");
          this.startPoll();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      onCmdKey(ev) {
        if (ev.key === "ArrowUp" || ev.key === "ArrowDown") {
          if (!this.history.length) return;
          ev.preventDefault();
          if (ev.key === "ArrowUp") this.histIdx = this.histIdx < 0 ? this.history.length - 1 : Math.max(0, this.histIdx - 1);
          else this.histIdx = this.histIdx < 0 ? -1 : this.histIdx + 1;
          if (this.histIdx >= this.history.length) this.histIdx = -1;
          this.cmd = this.histIdx < 0 ? "" : this.history[this.histIdx];
        } else if (ev.key === "c" && ev.ctrlKey && !this.cmd) {
          ev.preventDefault();
          this.sendKey("c");
        }
      },
      async sendKey(key) {
        if (!this.requireConn()) return;
        try {
          await window.gmApi.call("server_send_key", key);
          this.startPoll();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async runScript(kind) {
        if (!this.requireConn()) return;
        try {
          await window.gmApi.call("server_save_form", this.formPayload());
          const data = await window.gmApi.call("server_run_script", kind);
          this.starting = !!(data && data.running);
          this.tab = "term";
          this.startPoll();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      toggleSnippets() {
        this.editSnippets = !this.editSnippets;
        if (!this.editSnippets) this.saveForm();
      },
      runSnippet(s) {
        this.tab = "term";
        this.send(s.cmd);
      },
      async copyLog() {
        try {
          await U.copyText(this.termView || "");
          U.toast("success", "终端输出已复制");
        } catch (err) {
          U.toast("error", U.errText(err) || "复制失败");
        }
      },
      clearLog() {
        this.logText = "";
      },
      async uploadPvf() {
        if (this.uploadingPvf) return;
        this.uploadingPvf = true;
        try {
          await window.gmApi.call("server_save_form", this.formPayload());
          const data = await window.gmApi.call("server_upload_pvf", "", "/home/neople/game/Script.pvf", true);
          if (data && data.cancelled) return;
          this.pullLog();
          U.toast("success", (data && data.message) || "上传 PVF 完成");
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.uploadingPvf = false;
        }
      },
      startSideResize(event) {
        U.startSplitDrag({
          event,
          axis: "x",
          min: 240,
          max: 520,
          startSize: this.sideW,
          onMove: (v) => { this.sideW = v; },
        });
      },

      // ---------- 文件 ----------
      openFilesTab() {
        this.tab = "files";
        if (this.form.connected && !this.files.length && !this.filesLoading) this.loadDir(this.cwd || "");
      },
      async loadDir(path) {
        if (!this.form.connected) return;
        this.filesLoading = true;
        try {
          const data = await window.gmApi.call("server_ls", path);
          this.cwd = (data && data.path) || path;
          this.pathInput = this.cwd;
          this.files = (data && data.items) || [];
          this.selection = [];
        } catch (err) {
          U.toast("error", U.errText(err));
          this.pathInput = this.cwd;
        } finally {
          this.filesLoading = false;
        }
      },
      refresh() {
        this.loadDir(this.cwd);
      },
      goUp() {
        this.loadDir(remoteParent(this.cwd));
      },
      onRowDbl(row) {
        if (row.dir) this.loadDir(row.path);
        else this.openEditor(row);
      },
      onRowCtx(row, _col, ev) {
        const t = this.$refs.fileTable;
        if (t && this.selection.indexOf(row) < 0) {
          t.clearSelection();
          t.toggleRowSelection(row, true);
        }
        this.openCtx(ev, "file", row);
      },
      onBlankCtx(ev) {
        if (ev.target && ev.target.closest && ev.target.closest("tr")) return;
        this.openCtx(ev, "blank", null);
      },
      selectedPaths() {
        if (this.selection.length) return this.selection.map(function (r) { return r.path; });
        return [];
      },
      fileIcon(row) {
        if (row.dir) return row.link ? "📁↗" : "📁";
        return row.link ? "🔗" : "📄";
      },
      async upload(mode) {
        if (!this.requireConn()) return;
        try {
          const data = await window.gmApi.call("server_upload", this.cwd, mode, this.compress);
          if (data && data.cancelled) return;
          this.xferOpen = true;
          this.startXferPoll();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async download(rows) {
        if (!this.requireConn()) return;
        const paths = (rows || this.selection).map(function (r) { return r.path; });
        if (!paths.length) {
          U.toast("warning", "先勾选要下载的文件");
          return;
        }
        try {
          const data = await window.gmApi.call("server_download", paths, this.compress);
          if (data && data.cancelled) return;
          this.xferOpen = true;
          this.startXferPoll();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async removeFiles(rows) {
        const list = rows || this.selection;
        if (!list.length) return;
        const names = list.slice(0, 6).map(function (r) { return r.name; }).join("\n") + (list.length > 6 ? "\n… 共 " + list.length + " 项" : "");
        const ok = await U.confirm("从服务器上彻底删除（不可恢复）：\n" + names, "删除文件", "error");
        if (!ok) return;
        try {
          await window.gmApi.call("server_delete", list.map(function (r) { return r.path; }));
          U.toast("success", "已删除 " + list.length + " 项");
          this.refresh();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      openNameDlg(action, row) {
        const d = this.nameDlg;
        d.action = action;
        d.row = row || null;
        if (action === "mkdir") { d.title = "新建文件夹"; d.label = "名称"; d.value = ""; }
        else if (action === "newfile") { d.title = "新建文件"; d.label = "名称"; d.value = ""; }
        else if (action === "rename") { d.title = "重命名"; d.label = "新名称"; d.value = row.name; }
        else if (action === "chmod") { d.title = "修改权限（" + (this.selection.length || 1) + " 项）"; d.label = "权限"; d.value = row && row.dir ? "755" : "644"; }
        d.visible = true;
        this.$nextTick(() => {
          const el = this.$refs.nameInput;
          if (el) { el.focus(); el.select(); }
        });
      },
      async submitNameDlg() {
        const d = this.nameDlg;
        const v = String(d.value || "").trim();
        if (!v) return;
        if (d.action !== "chmod" && v.indexOf("/") >= 0) {
          U.toast("warning", "名称里不能有 /");
          return;
        }
        try {
          if (d.action === "mkdir") await window.gmApi.call("server_mkdir", remoteJoin(this.cwd, v));
          else if (d.action === "newfile") {
            await window.gmApi.call("server_exec", "touch -- " + shQuote(remoteJoin(this.cwd, v)), 30);
          } else if (d.action === "rename") {
            if (v === d.row.name) { d.visible = false; return; }
            await window.gmApi.call("server_rename", d.row.path, remoteJoin(this.cwd, v));
          } else if (d.action === "chmod") {
            const paths = this.selection.length ? this.selectedPaths() : [d.row.path];
            await window.gmApi.call("server_chmod", paths, v);
          }
          d.visible = false;
          this.refresh();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async copyPath(row) {
        try {
          await U.copyText(row ? row.path : this.cwd);
          U.toast("success", "路径已复制");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      cdInTerminal(row) {
        const dir = row ? (row.dir ? row.path : remoteParent(row.path)) : this.cwd;
        this.tab = "term";
        this.send("cd " + shQuote(dir));
      },
      async extractHere(row) {
        const n = row.name.toLowerCase();
        let cmd;
        if (/\.(tar\.gz|tgz|tar|tar\.bz2|tbz2|tar\.xz|txz)$/.test(n)) cmd = "tar -xf " + shQuote(row.path) + " -C " + shQuote(this.cwd);
        else if (/\.zip$/.test(n)) cmd = "unzip -o " + shQuote(row.path) + " -d " + shQuote(this.cwd);
        else if (/\.gz$/.test(n)) cmd = "gunzip -kf " + shQuote(row.path);
        else { U.toast("warning", "不认识的压缩格式"); return; }
        this.filesLoading = true;
        try {
          const r = await window.gmApi.call("server_exec", cmd, 1800);
          if (r && r.exit !== 0) U.toast("error", "解压失败：" + ((r.error || r.output || "").trim() || ("退出码 " + r.exit)));
          else U.toast("success", "已解压到当前目录");
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.filesLoading = false;
          this.refresh();
        }
      },
      isArchive(row) {
        return !!row && !row.dir && /\.(tar\.gz|tgz|tar|tar\.bz2|tbz2|tar\.xz|txz|zip|gz)$/i.test(row.name);
      },
      async openEditor(row) {
        if (!row || row.dir) return;
        this.filesLoading = true;
        try {
          const data = await window.gmApi.call("server_read_text", row.path);
          const e = this.editor;
          e.path = row.path;
          e.text = data.text || "";
          e.encoding = data.encoding || "utf-8";
          e.bom = !!data.bom;
          e.dirty = false;
          e.visible = true;
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.filesLoading = false;
        }
      },
      async saveEditor(close) {
        const e = this.editor;
        e.saving = true;
        try {
          await window.gmApi.call("server_write_text", e.path, e.text, e.encoding, e.bom);
          e.dirty = false;
          U.toast("success", "已保存 " + e.path);
          if (close) e.visible = false;
          this.refresh();
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          e.saving = false;
        }
      },
      async closeEditor() {
        if (this.editor.dirty) {
          const ok = await U.confirm("文件改了还没保存，确定关闭？", "关闭编辑");
          if (!ok) return;
        }
        this.editor.visible = false;
      },
      onEditorKey(ev) {
        if (ev.key === "s" && ev.ctrlKey) {
          ev.preventDefault();
          this.saveEditor(false);
        } else if (ev.key === "Tab") {
          ev.preventDefault();
          const el = ev.target;
          const s = el.selectionStart, t = el.selectionEnd;
          this.editor.text = this.editor.text.slice(0, s) + "    " + this.editor.text.slice(t);
          this.editor.dirty = true;
          this.$nextTick(function () { el.selectionStart = el.selectionEnd = s + 4; });
        }
      },

      // ---------- 传输 ----------
      startXferPoll() {
        this.xferBusy = true;
        U.startTimer(this, "xfer", this.pullTransfers, 600);
        this.pullTransfers();
      },
      async pullTransfers() {
        try {
          const data = await window.gmApi.call("server_transfers");
          const before = {};
          this.transfers.forEach(function (t) { before[t.id] = t.state; });
          const list = (data && data.items) || [];
          let refresh = false;
          const self = this;
          list.forEach(function (t) {
            if (before[t.id] === "running" && t.state !== "running") {
              if (t.state === "done") {
                U.toast("success", (t.kind === "up" ? "上传完成：" : "下载完成：") + t.title);
                if (t.kind === "up") refresh = true;
              } else if (t.state === "error") {
                U.toast("error", (t.kind === "up" ? "上传失败：" : "下载失败：") + t.message);
              }
            }
          });
          this.transfers = list;
          this.xferBusy = !!(data && data.busy);
          if (!this.xferBusy) U.stopTimer(this, "xfer");
          if (refresh && self.tab === "files") self.refresh();
        } catch (err) {
          U.stopTimer(this, "xfer");
        }
      },
      async cancelXfer(t) {
        try {
          await window.gmApi.call("server_transfer_cancel", t.id);
          this.pullTransfers();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async clearXfers() {
        try {
          const data = await window.gmApi.call("server_transfers_clear");
          this.transfers = (data && data.items) || [];
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      xferPct(t) {
        if (t.state === "done") return 100;
        if (!t.total) return 0;
        return Math.min(100, Math.floor(t.done * 100 / t.total));
      },
      xferSpeed(t) {
        return t.speed > 0 ? U.formatSize(t.speed) + "/s" : "";
      },
    },
    template: `
      <div class="page-server" v-loading="loading" @click="hideCtx">
        <div class="srv-head">
          <div class="srv-status" :class="{ on: form.connected, starting: starting }">
            <span class="srv-dot"></span>
            <div class="srv-status-text">
              <span class="srv-status-main">{{ statusLabel }}</span>
              <span class="srv-status-sub">{{ form.connected_label || (form.host ? (form.user + '@' + form.host + ':' + form.port) : '还没配置服务器地址') }}</span>
            </div>
          </div>
          <div class="srv-head-actions">
            <select class="srv-pick" :value="form.id" title="切换服务器" @change="selectServer($event.target.value)">
              <option v-for="s in form.servers" :key="s.id" :value="s.id">{{ s.name || s.host || '(未命名)' }}{{ s.id === form.connected_id ? '  ●' : '' }}</option>
            </select>
            <button class="btn primary" type="button" :disabled="busy || form.connected" @click="connect">{{ busy ? '连接中...' : '连接' }}</button>
            <button class="btn" type="button" :disabled="!form.connected_id" @click="disconnect">断开</button>
            <span class="srv-sep"></span>
            <button class="btn enable" type="button" :disabled="!form.connected || starting" @click="runScript('start')">启动</button>
            <button class="btn danger" type="button" :disabled="!form.connected" @click="runScript('stop')">停止</button>
            <button class="btn" type="button" :disabled="!form.connected" @click="runScript('restart')">重启</button>
            <button class="btn" type="button" :disabled="uploadingPvf" title="上传本地 Script.pvf 覆盖服务端 /home/neople/game/Script.pvf" @click="uploadPvf">{{ uploadingPvf ? '上传中...' : '上传 PVF' }}</button>
          </div>
        </div>

        <div class="srv-body">
          <div class="srv-side" :style="{ width: sideW + 'px', minWidth: '240px', flex: '0 0 auto' }">
            <div class="srv-card">
              <div class="srv-card-title srv-card-title-row">
                <span>连接配置</span>
                <span class="spacer"></span>
                <button class="btn mini-btn" type="button" title="新建一台服务器" @click="addServer(false)">新建</button>
                <button class="btn mini-btn" type="button" title="复制当前配置为新服务器" @click="addServer(true)">复制</button>
                <button class="btn mini-btn danger" type="button" :disabled="form.servers.length <= 1" @click="removeServer">删除</button>
              </div>
              <label class="srv-row"><span>名称</span><input v-model="form.name" placeholder="例如 正式服 / 测试机" @blur="saveForm"></label>
              <div class="srv-grid-2">
                <label class="srv-row srv-row-ip"><span>IP</span><input v-model="form.host" placeholder="192.168.x.x" @blur="saveForm"></label>
                <label class="srv-row srv-row-port"><span>端口</span><input v-model.number="form.port" @blur="saveForm"></label>
              </div>
              <div class="srv-grid-2">
                <label class="srv-row"><span>用户</span><input v-model="form.user" @blur="saveForm"></label>
                <label class="srv-row">
                  <span>密码</span>
                  <input :type="showPwd ? 'text' : 'password'" v-model="form.password" placeholder="用密钥可空" @blur="saveForm" @keydown.enter="connect">
                </label>
              </div>
              <label class="srv-row">
                <span>密钥</span>
                <input v-model="form.key_path" placeholder="可选 PEM 私钥路径" @blur="saveForm">
                <button class="btn" type="button" @click="pickKey">浏览</button>
              </label>
              <label class="srv-row"><span>目录</span><input v-model="form.home_dir" placeholder="文件页默认打开的目录（空 = 用户主目录）" @blur="saveForm"></label>
              <label class="srv-check"><input type="checkbox" v-model="showPwd"> 显示密码</label>
            </div>
            <div class="srv-card">
              <div class="srv-card-title">启停脚本</div>
              <label class="srv-row"><span>启动</span><input v-model="form.start_cmd" placeholder="cd /root && ./run" @blur="saveForm"></label>
              <label class="srv-row"><span>停止</span><input v-model="form.stop_cmd" placeholder="cd /root && ./stop" @blur="saveForm"></label>
            </div>
            <div class="srv-card">
              <div class="srv-card-title srv-card-title-row">
                <span>常用命令</span>
                <span class="spacer"></span>
                <button class="btn mini-btn" type="button" @click="toggleSnippets">{{ editSnippets ? '完成' : '编辑' }}</button>
              </div>
              <template v-if="editSnippets">
                <textarea class="srv-snip-edit" v-model="form.snippets" spellcheck="false"></textarea>
                <div class="srv-note">一行一条命令；行尾写「 # 名称」可以给按钮起名，例如：<br>tail -f /home/neople/game/log/siroco11.log # 看频道日志</div>
              </template>
              <div v-else class="srv-snips">
                <button v-for="(s, i) in snippets" :key="i" class="srv-snip" type="button" :title="s.cmd" :disabled="!form.connected" @click="runSnippet(s)">{{ s.label }}</button>
                <span v-if="!snippets.length" class="srv-note">还没有常用命令，点「编辑」添加</span>
              </div>
            </div>
          </div>

          <div class="pane-split-handle vertical" title="拖动调整配置栏宽度" @mousedown.prevent="startSideResize"></div>

          <div class="srv-main">
            <div class="inner-tabs srv-tabs">
              <button class="inner-tab" :class="{ active: tab === 'term' }" type="button" @click="tab = 'term'">终端</button>
              <button class="inner-tab" :class="{ active: tab === 'files' }" type="button" @click="openFilesTab">文件</button>
              <span class="spacer"></span>
              <button v-if="transfers.length" class="srv-xfer-toggle" type="button" @click="xferOpen = !xferOpen">
                传输 {{ runningXfer ? ('(' + runningXfer + ' 进行中)') : '' }} {{ xferOpen ? '▾' : '▸' }}
              </button>
            </div>

            <div class="srv-term" v-show="tab === 'term'">
              <textarea
                ref="logBox"
                class="srv-log"
                readonly
                spellcheck="false"
                placeholder="先连接服务器。这里是 SSH 终端输出（颜色会去掉）；vim / top 这类全屏程序不适合在这里用。"
                :value="termView"
                @scroll="onLogScroll"
              ></textarea>
              <div class="srv-cmdline">
                <span class="srv-cmd-prefix">$</span>
                <input v-model="cmd" spellcheck="false" :disabled="!form.connected" placeholder="输入命令回车执行，↑↓ 翻历史" title="空输入时按 Ctrl+C = 中断当前命令" @keydown.enter="send()" @keydown="onCmdKey">
                <button class="btn primary" type="button" :disabled="!form.connected" @click="send()">执行</button>
                <button class="btn" type="button" :disabled="!form.connected" title="中断当前命令（Ctrl+C）" @click="sendKey('c')">Ctrl+C</button>
                <button class="btn" type="button" :disabled="!form.connected" title="发送字母 q（退出 less / top 等）" @click="sendKey('q')">q</button>
                <button class="btn" type="button" :disabled="!termView" @click="clearLog">清屏</button>
                <button class="btn" type="button" :disabled="!termView" @click="copyLog">复制</button>
              </div>
            </div>

            <div class="srv-files" v-show="tab === 'files'" v-loading="filesLoading">
              <div class="srv-pathbar">
                <button class="btn" type="button" :disabled="!form.connected || cwd === '/'" title="上一级" @click="goUp">↑</button>
                <button class="btn" type="button" :disabled="!form.connected" title="刷新" @click="refresh">刷新</button>
                <button class="btn" type="button" :disabled="!form.connected" title="回到默认目录" @click="loadDir('')">⌂</button>
                <input class="srv-path-input" v-model="pathInput" spellcheck="false" placeholder="/home/neople/game" @keydown.enter="loadDir(pathInput)">
                <button class="btn" type="button" :disabled="!form.connected" @click="loadDir(pathInput)">转到</button>
              </div>
              <div class="srv-crumbs" v-if="cwd">
                <template v-for="(c, i) in crumbs" :key="c.path">
                  <a class="srv-crumb" @click="loadDir(c.path)">{{ c.name }}</a><span v-if="i > 0 && i < crumbs.length - 1" class="srv-crumb-sep">/</span>
                </template>
              </div>
              <div class="srv-filebar">
                <button class="btn primary" type="button" :disabled="!form.connected" @click="upload('files')">上传文件</button>
                <button class="btn" type="button" :disabled="!form.connected" @click="upload('folder')">上传文件夹</button>
                <button class="btn" type="button" :disabled="!form.connected || !selection.length" @click="download()">下载{{ selection.length ? ' (' + selection.length + ')' : '' }}</button>
                <span class="srv-sep"></span>
                <button class="btn" type="button" :disabled="!form.connected" @click="openNameDlg('mkdir')">新建文件夹</button>
                <button class="btn" type="button" :disabled="!form.connected" @click="openNameDlg('newfile')">新建文件</button>
                <button class="btn danger" type="button" :disabled="!form.connected || !selection.length" @click="removeFiles()">删除</button>
                <span class="spacer"></span>
                <label class="srv-check" title="文件夹 / 多个文件会先打成 tar 包一次传完；勾上后还会 gzip 压缩（PVF、NPK 这类压不动的文件会自动跳过压缩）">
                  <input type="checkbox" v-model="compress"> 压缩传输
                </label>
              </div>
              <div class="srv-file-table" @contextmenu.prevent="onBlankCtx">
                <gm-table
                  ref="fileTable"
                  :data="files"
                  height="100%"
                  row-key="path"
                  highlight-current-row
                  :empty-text="form.connected ? '空目录' : '先连接服务器'"
                  @selection-change="(rows) => selection = rows"
                  @row-dblclick="onRowDbl"
                  @row-contextmenu="onRowCtx"
                >
                  <gm-col type="selection" width="36" />
                  <gm-col label="名称" min-width="160" align="left">
                    <template #default="{ row }"><span class="srv-fname" :class="{ dir: row.dir }" :title="row.path"><i class="srv-ficon">{{ fileIcon(row) }}</i>{{ row.name }}</span></template>
                  </gm-col>
                  <gm-col label="大小" width="80" align="right">
                    <template #default="{ row }">{{ row.dir ? '' : formatSize(row.size) }}</template>
                  </gm-col>
                  <gm-col prop="mtime" label="修改时间" width="128" />
                  <gm-col prop="perm" label="权限" width="88" />
                </gm-table>
              </div>
              <div class="srv-file-foot">{{ files.length }} 项{{ selection.length ? '，已选 ' + selection.length + ' 项' : '' }}　·　双击文件夹进入、双击文件在线编辑，右键更多操作</div>
            </div>

            <div class="srv-xfers" v-if="transfers.length && xferOpen">
              <div class="srv-xfers-head">
                <span>传输列表</span>
                <span class="spacer"></span>
                <button class="btn mini-btn" type="button" @click="clearXfers">清除已完成</button>
              </div>
              <div class="srv-xfer-list">
                <div v-for="t in transfers" :key="t.id" class="srv-xfer" :class="t.state">
                  <span class="srv-xfer-kind">{{ t.kind === 'up' ? '↑' : '↓' }}</span>
                  <div class="srv-xfer-main">
                    <div class="srv-xfer-title" :title="t.title">{{ t.title }}</div>
                    <div class="srv-xfer-bar"><i :style="{ width: xferPct(t) + '%' }"></i></div>
                    <div class="srv-xfer-sub">
                      {{ t.phase }}<template v-if="t.mode"> · {{ t.mode }}</template>
                      <template v-if="t.state === 'running'"> · {{ xferPct(t) }}% {{ xferSpeed(t) }}</template>
                      <template v-else> · {{ t.seconds }} 秒</template>
                      <template v-if="t.message"> · {{ t.message }}</template>
                    </div>
                  </div>
                  <button v-if="t.state === 'running'" class="btn mini-btn" type="button" @click="cancelXfer(t)">取消</button>
                </div>
              </div>
            </div>
          </div>
        </div>

        <div v-show="ctx.visible && ctx.kind === 'file'" class="acct-ctx" :style="ctxStyle" @click.stop>
          <template v-if="ctx.row">
            <button v-if="ctx.row.dir" class="ctx-item" type="button" @click="loadDir(ctx.row.path); hideCtx()">打开</button>
            <button v-else class="ctx-item" type="button" @click="openEditor(ctx.row); hideCtx()">在线编辑</button>
            <button v-if="isArchive(ctx.row)" class="ctx-item" type="button" @click="extractHere(ctx.row); hideCtx()">解压到当前目录</button>
            <button class="ctx-item" type="button" @click="download(); hideCtx()">下载{{ selection.length > 1 ? '（' + selection.length + ' 项）' : '' }}</button>
            <div class="ctx-sep"></div>
            <button class="ctx-item" type="button" :disabled="selection.length > 1" @click="openNameDlg('rename', ctx.row); hideCtx()">重命名</button>
            <button class="ctx-item" type="button" @click="openNameDlg('chmod', ctx.row); hideCtx()">修改权限</button>
            <button class="ctx-item" type="button" @click="copyPath(ctx.row); hideCtx()">复制路径</button>
            <button class="ctx-item" type="button" @click="cdInTerminal(ctx.row); hideCtx()">在终端中打开</button>
            <div class="ctx-sep"></div>
            <button class="ctx-item danger" type="button" @click="removeFiles(); hideCtx()">删除{{ selection.length > 1 ? '（' + selection.length + ' 项）' : '' }}</button>
          </template>
        </div>
        <div v-show="ctx.visible && ctx.kind === 'blank'" class="acct-ctx" :style="ctxStyle" @click.stop>
          <button class="ctx-item" type="button" @click="refresh(); hideCtx()">刷新</button>
          <button class="ctx-item" type="button" @click="upload('files'); hideCtx()">上传文件</button>
          <button class="ctx-item" type="button" @click="upload('folder'); hideCtx()">上传文件夹</button>
          <button class="ctx-item" type="button" @click="openNameDlg('mkdir'); hideCtx()">新建文件夹</button>
          <button class="ctx-item" type="button" @click="openNameDlg('newfile'); hideCtx()">新建文件</button>
          <button class="ctx-item" type="button" @click="copyPath(null); hideCtx()">复制当前路径</button>
          <button class="ctx-item" type="button" @click="cdInTerminal(null); hideCtx()">在终端中打开</button>
        </div>

        <gm-dialog v-model="nameDlg.visible" :title="nameDlg.title" width="400px">
          <div class="dlg-form">
            <label><span>{{ nameDlg.label }}</span><input ref="nameInput" type="text" v-model="nameDlg.value" spellcheck="false" @keyup.enter="submitNameDlg"></label>
            <div v-if="nameDlg.action === 'chmod'" class="srv-note">数字（755 / 644）或符号（+x、u+x）。文件夹只改自身，不递归。</div>
          </div>
          <template #footer>
            <button class="btn" type="button" @click="nameDlg.visible = false">取消</button>
            <button class="btn primary" type="button" @click="submitNameDlg">确定</button>
          </template>
        </gm-dialog>

        <gm-dialog v-model="editor.visible" :title="'编辑 ' + editor.path" width="860px" :close-on-mask="false">
          <textarea class="srv-editor" v-model="editor.text" spellcheck="false" wrap="off" @input="editor.dirty = true" @keydown="onEditorKey"></textarea>
          <div class="srv-note">编码 {{ editor.encoding }}{{ editor.bom ? ' (BOM)' : '' }} · Ctrl+S 保存 · 保存时保留原文件权限</div>
          <template #footer>
            <button class="btn" type="button" @click="closeEditor">关闭</button>
            <button class="btn" type="button" :disabled="editor.saving" @click="saveEditor(false)">保存</button>
            <button class="btn primary" type="button" :disabled="editor.saving" @click="saveEditor(true)">保存并关闭</button>
          </template>
        </gm-dialog>
      </div>
    `,
  };

  window.GM_PAGE_COMPONENTS["page-server"] = window.PageServer;
})();
