/** 备份 / 角色备份 / 活动 / 在线福利 / 服务器 / 任务 / 炸角色 / 全服搜索 / 其它。共用函数见 共用函数.md。 */
(function () {
  const U = window.gmUtil;
  const I = window.gmItem;

  function bind(name, component) {
    window.GM_PAGE_COMPONENTS[name] = component;
  }

  const opsMixin = {
    methods: {
      formatSize: U.formatSize,
      hasChar: U.hasChar,
      hasAccount: U.hasAccount,
    },
  };

  /** 登录器配置页：和悬浮登录器共用同一份配置（state.launcher），任一边保存另一边自动刷新。 */
  window.PageLauncher = {
    name: "page-launcher",
    props: ["info", "current", "launcher", "syncSeq"],
    emits: ["launcher-changed", "save-launcher", "reload-launcher"],
    data() {
      return {
        busy: false,
        showKeys: false,
        reg: { account: "", password: "" },
      };
    },
    computed: {
      form() {
        return this.launcher || {};
      },
    },
    mounted() {
      this.$emit("reload-launcher");
    },
    methods: {
      save() {
        this.$emit("save-launcher", true);
      },
      payload(extra) {
        const p = Object.assign({}, this.form, { _from: window.__MB_PREFIX__ || "mb_" }, extra || {});
        delete p.loading;
        return p;
      },
      async run(fn) {
        if (this.busy) return;
        this.busy = true;
        try {
          await fn();
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.busy = false;
        }
      },
      login() {
        return this.run(async () => {
          const data = await window.gmApi.call("launcher_launch", this.payload({ use_fixed_token: false, login_by: "account" }));
          U.toast("success", (data && data.message) || "已启动");
        });
      },
      register() {
        return this.run(async () => {
          const pwd = String(this.reg.password || "");
          const data = await window.gmApi.call(
            "launcher_register",
            this.reg.account, pwd, pwd, "",
            this.form.give_cera, this.form.give_cera_point, this.form.give_avatar_coin
          );
          this.form.account = this.reg.account;
          this.form.password = pwd;
          this.reg = { account: "", password: "" };
          U.toast("success", (data && data.message) || "注册成功");
          this.save();
        });
      },
      copyPvf() {
        return this.run(async () => {
          await window.gmApi.call("launcher_save_settings", this.payload());
          const data = await window.gmApi.call("launcher_copy_pvf", { client_dir: this.form.client_dir });
          U.toast("success", (data && data.message) || "完成");
        });
      },
      async pickDir() {
        try {
          const r = await window.gmApi.call("launcher_pick_client_dir");
          if (!r || r.cancelled || !r.path) return;
          this.form.client_dir = r.path;
          this.save();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async importDir() {
        try {
          const picked = await window.gmApi.call("launcher_pick_config_dir");
          if (!picked || picked.cancelled || !picked.path) return;
          await window.gmApi.call("launcher_import_config", picked.path);
          this.$emit("reload-launcher");
          U.toast("success", "已导入");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
    },
    template: `
      <div class="ops-workspace page-launcher lp">
        <div class="lp-grid">
          <section class="lp-box">
            <div class="lp-head"><span>登录</span><button class="btn" type="button" @click="$root.openLauncher">悬浮窗</button></div>
            <label class="lp-row"><span>服务器地址</span><input v-model="form.server_address" @blur="save"></label>
            <label class="lp-row"><span>账号</span><input v-model="form.account" @blur="save" @keydown.enter="login"></label>
            <label class="lp-row"><span>密码</span><input type="password" v-model="form.password" @blur="save" @keydown.enter="login"></label>
            <div class="lp-checks">
              <label class="check"><input type="checkbox" v-model="form.kill_dnf" @change="save"> 结束游戏</label>
              <label class="check"><input type="checkbox" v-model="form.copy_pvf" @change="save"> 自动复制</label>
              <label class="check"><input type="checkbox" v-model="form.remember_password" @change="save"> 记住密码</label>
            </div>
            <div class="lp-acts"><button class="btn primary" type="button" :disabled="busy" @click="login">登陆</button></div>
          </section>

          <section class="lp-box">
            <div class="lp-head"><span>客户端</span></div>
            <div class="lp-row">
              <span>客户端目录</span>
              <input v-model="form.client_dir" @blur="save">
              <button class="btn" type="button" @click="pickDir">浏览</button>
            </div>
            <div class="lp-acts"><button class="btn" type="button" :disabled="busy" @click="copyPvf">复制PVF</button></div>

            <div class="lp-head lp-sub"><span>注册</span></div>
            <label class="lp-row"><span>账号</span><input v-model="reg.account"></label>
            <label class="lp-row"><span>密码</span><input type="password" v-model="reg.password" @keydown.enter="register"></label>
            <div class="lp-checks">
              <label class="check"><input type="checkbox" v-model="form.give_cera" @change="save"> 点券</label>
              <label class="check"><input type="checkbox" v-model="form.give_cera_point" @change="save"> 代币</label>
              <label class="check"><input type="checkbox" v-model="form.give_avatar_coin" @change="save"> 时装币</label>
            </div>
            <div class="lp-acts"><button class="btn" type="button" :disabled="busy" @click="register">注册</button></div>
          </section>
        </div>

        <div class="lp-keys-toggle"><button class="lp-link" type="button" @click="showKeys = !showKeys">密钥</button></div>
        <section class="lp-box lp-keys" v-if="showKeys">
          <div class="lp-row">
            <select v-model="form.token_mode" @change="save">
              <option value="public">公钥</option>
              <option value="private">私钥</option>
            </select>
            <input v-model="form.fixed_token" placeholder="固定Token" @blur="save">
            <button class="btn" type="button" @click="importDir">导入目录</button>
          </div>
          <textarea v-model="form.public_key" spellcheck="false" placeholder="公钥" @blur="save"></textarea>
          <textarea v-model="form.private_key" spellcheck="false" placeholder="私钥" @blur="save"></textarea>
        </section>
      </div>
    `,
  };

  window.PageBackup = {
    name: "page-backup",
    mixins: [opsMixin],
    props: ["info"],
    data() {
      return {
        loading: false,
        dbPaneW: 260,
        skipLogTables: false,
        databases: [],
        selectedDbs: [],
        sets: [],
        files: [],
        currentSet: null,
        selectedFiles: [],
        job: { running: false, state: "idle", message: "", percent: 0 },
      };
    },
    computed: {
      running() {
        return !!(this.job && this.job.running);
      },
      percent() {
        return Math.max(4, Math.min(100, Math.round(Number((this.job && this.job.percent) || 0))));
      },
    },
    mounted() {
      this.reload();
      this.resumeJob();
    },
    beforeUnmount() {
      if (this.timer) clearTimeout(this.timer);
    },
    methods: {
      startDbPaneResize(event) {
        U.startSplitDrag({
          event, axis: "x", min: 170, max: 500, startSize: this.dbPaneW,
          onMove: (v) => { this.dbPaneW = v; },
        });
      },
      async reload() {
        this.loading = true;
        try {
          if (this.info.db_connected) {
            const dbs = await window.gmApi.call("backup_list_databases");
            this.databases = (dbs && dbs.databases) || [];
            this.$nextTick(() => this.selectAllDbs());
          }
          const s = await window.gmApi.call("backup_list_sets");
          this.sets = (s && s.sets) || [];
          if (this.currentSet) await this.openSet(this.currentSet);
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.loading = false;
        }
      },
      selectAllDbs() {
        const t = this.$refs.dbTable;
        if (t) this.databases.forEach((row) => t.toggleRowSelection(row, true));
      },
      clearAllDbs() {
        const t = this.$refs.dbTable;
        if (t) t.clearSelection();
      },
      async openSet(row) {
        if (!row) return;
        try {
          const data = await window.gmApi.call("backup_list_files", row.path);
          this.files = (data && data.files) || [];
          this.currentSet = row;
          this.selectedFiles = [];
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      backSets() {
        this.currentSet = null;
        this.files = [];
        this.selectedFiles = [];
      },
      async resumeJob() {
        try {
          const j = await window.gmApi.call("backup_status");
          if (j && j.running) {
            this.job = j;
            this.watchJob();
          }
        } catch (e) {}
      },
      watchJob() {
        if (this.timer) clearTimeout(this.timer);
        const tick = async () => {
          try {
            this.job = (await window.gmApi.call("backup_status")) || {};
          } catch (err) {
            this.job = { running: false, state: "idle" };
          }
          if (this.job.running) {
            this.timer = setTimeout(tick, 500);
            return;
          }
          const st = this.job.state;
          U.toast(st === "error" ? "error" : (st === "cancelled" || this.job.failed ? "warning" : "success"),
            this.job.message || this.job.error || "完成");
          this.reload();
        };
        tick();
      },
      async doBackup() {
        if (!U.requireDb(this.info)) return;
        const names = this.selectedDbs.length ? this.selectedDbs : this.databases.map((r) => r.name);
        if (!names.length) {
          U.toast("warning", "没有可备份的数据库");
          return;
        }
        const ok = await U.confirm("备份 " + names.length + " 个数据库？", "备份");
        if (!ok) return;
        try {
          this.job = await window.gmApi.call("backup_start", names, !!this.skipLogTables);
          this.watchJob();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async doRestore() {
        if (!U.requireDb(this.info)) return;
        if (!this.selectedFiles.length) {
          U.toast("warning", "请先进入备份集并勾选数据库");
          return;
        }
        const names = this.selectedFiles.map((r) => r.db).join("、");
        const ok = await U.confirm("用备份覆盖：" + names + "？", "还原", "error");
        if (!ok) return;
        try {
          const items = this.selectedFiles.map((r) => ({ path: r.path, db: r.db }));
          this.job = await window.gmApi.call("backup_restore", items);
          this.watchJob();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async cancelJob() {
        try {
          await window.gmApi.call("backup_cancel");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async verifyFile(row) {
        try {
          const r = await window.gmApi.call("backup_verify", row.path);
          if (r && r.ok) U.toast("success", row.db + "：" + r.tables + " 表 / " + r.rows + " 行");
          else U.toast("error", row.db + "：" + ((r && r.message) || "校验失败"));
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async deleteFiles() {
        if (!this.selectedFiles.length) return;
        const ok = await U.confirm("删除勾选的 " + this.selectedFiles.length + " 个备份文件？", "删除", "error");
        if (!ok) return;
        try {
          await window.gmApi.call("backup_delete_files", this.selectedFiles.map((r) => r.path));
          await this.reload();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async deleteSet(row) {
        const ok = await U.confirm("删除备份集 " + row.name + "？", "删除", "error");
        if (!ok) return;
        try {
          await window.gmApi.call("backup_delete_set", row.path);
          if (this.currentSet && this.currentSet.path === row.path) this.backSets();
          await this.reload();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async openDir() {
        try {
          await window.gmApi.call("backup_open_dir", (this.currentSet && this.currentSet.path) || "");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
    },
    template: `
      <div class="ops-workspace page-backup" v-loading="loading">
        <div class="ops-bar">
          <button class="btn primary" type="button" :disabled="running" @click="doBackup">备份</button>
          <button class="btn" type="button" :disabled="running || !selectedFiles.length" @click="doRestore">还原</button>
          <button class="btn" type="button" v-if="running" @click="cancelJob">取消</button>
          <label class="pvf-detail-check"><input type="checkbox" v-model="skipLogTables"> 跳过日志表</label>
          <span class="spacer"></span>
          <button class="btn" type="button" @click="openDir">打开目录</button>
          <button class="btn" type="button" @click="reload">刷新</button>
        </div>
        <div class="crash-progress" v-if="running">
          <div class="crash-progress-bar"><span :style="{ width: percent + '%' }"></span></div>
          <div class="crash-progress-text">
            <span>{{ job.message }}</span>
            <span>{{ percent }}%</span>
          </div>
        </div>
        <div class="ops-split bk-split">
          <div class="ops-pane bk-db-pane" :style="{ width: dbPaneW + 'px', minWidth: '170px', flex: '0 0 auto' }">
            <div class="pane-head cb-pane-head">
              <span>数据库 {{ selectedDbs.length }}/{{ databases.length }}</span>
              <span class="spacer"></span>
              <button class="btn mini-btn" type="button" @click="selectAllDbs">全选</button>
              <button class="btn mini-btn" type="button" @click="clearAllDbs">清空</button>
            </div>
            <div class="ops-table">
              <gm-table :data="databases" height="100%" ref="dbTable" empty-text="未连接" @selection-change="rows => selectedDbs = rows.map(r => r.name)">
                <gm-col type="selection" width="40" />
                <gm-col prop="name" label="数据库" min-width="140" show-overflow-tooltip />
              </gm-table>
            </div>
          </div>
          <div class="pane-split-handle vertical" @mousedown.prevent="startDbPaneResize"></div>
          <div class="ops-pane wide bk-archive-pane">
            <div class="pane-head cb-pane-head">
              <span>{{ currentSet ? currentSet.name : '备份集' }}</span>
              <span class="spacer"></span>
              <button v-if="currentSet" class="btn mini-btn danger" type="button" :disabled="running || !selectedFiles.length" @click="deleteFiles">删除勾选</button>
              <button v-if="currentSet" class="btn mini-btn" type="button" @click="backSets">返回</button>
            </div>
            <div class="ops-table" v-if="!currentSet">
              <gm-table :data="sets" height="100%" empty-text="暂无备份" @row-dblclick="openSet">
                <gm-col prop="name" label="备份集" min-width="170" show-overflow-tooltip />
                <gm-col prop="count" label="库数" width="70" align="center" />
                <gm-col label="大小" width="96" align="right">
                  <template #default="{ row }">{{ formatSize(row.size) }}</template>
                </gm-col>
                <gm-col prop="mtime_text" label="时间" width="158" />
                <gm-col label="" width="124" align="right">
                  <template #default="{ row }">
                    <button class="btn mini-btn primary" type="button" @click="openSet(row)">进入</button>
                    <button class="btn mini-btn danger" type="button" :disabled="running" @click="deleteSet(row)">删除</button>
                  </template>
                </gm-col>
              </gm-table>
            </div>
            <div class="ops-table" v-else>
              <gm-table :data="files" height="100%" empty-text="空" @selection-change="rows => selectedFiles = rows">
                <gm-col type="selection" width="40" />
                <gm-col prop="db" label="数据库" min-width="150" show-overflow-tooltip />
                <gm-col prop="tables" label="表" width="64" align="right" />
                <gm-col prop="rows" label="行数" width="100" align="right" />
                <gm-col label="大小" width="96" align="right">
                  <template #default="{ row }">{{ formatSize(row.size) }}</template>
                </gm-col>
                <gm-col label="" width="70" align="center">
                  <template #default="{ row }">
                    <button class="btn mini-btn" type="button" :disabled="running" @click.stop="verifyFile(row)">校验</button>
                  </template>
                </gm-col>
              </gm-table>
            </div>
          </div>
        </div>
      </div>
    `,
  };

  window.PageCharBackup = {
    name: "page-char-backup",
    mixins: [opsMixin],
    props: ["info", "current"],
    emits: ["select-char", "select-account", "open"],
    data() {
      return {
        mode: "backup",
        loading: false,
        busy: false,
        sideW: 310,
        tables: [],
        selectedTables: [],
        files: [],
        currentFile: "",
        inspecting: false,
        inspectInfo: null,
        targetUid: "",
        keepTargetName: true,
        safetyBackup: true,
        // 角色克隆状态
        cloneSrc: null,
        cloneDst: null,
        cloneSearchType: "charac_name",
        cloneKeyword: "",
        cloneSearching: false,
        cloneResults: [],
      };
    },
    computed: {
      targetText() {
        return U.formatTarget(this.current, "请先在上方选中角色");
      },
      canClone() {
        return !!(
          this.info &&
          this.info.db_connected &&
          this.cloneSrc &&
          this.cloneDst &&
          Number(this.cloneSrc.cno) !== Number(this.cloneDst.cno) &&
          this.selectedTables.length &&
          !this.busy
        );
      },
    },
    mounted() {
      this.reload();
      if (U.hasChar(this.current)) {
        this.hydrateRole("dst", this.current.cno);
      }
    },
    methods: {
      startSideResize(event) {
        U.startSplitDrag({
          event,
          axis: "x",
          reverse: true,
          min: 220,
          max: 520,
          startSize: this.sideW,
          onMove: (v) => { this.sideW = v; },
        });
      },
      async reload() {
        this.loading = true;
        try {
          const data = await window.gmApi.call("char_backup_list");
          this.files = (data && data.files) || [];
          this.tables = (data && data.tables) || [];
          if (!this.selectedTables.length) {
            this.selectedTables = this.tables.filter((item) => item.default).map((item) => item.key);
          }
          if (this.currentFile) {
            const exists = this.files.some((f) => f.path === this.currentFile);
            if (!exists && !this.inspectInfo) this.inspectFile(this.currentFile);
          }
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.loading = false;
        }
      },
      kindClass(kind) {
        if (kind === "account_risk") return "tag-danger";
        if (kind === "account") return "tag-risk";
        return "";
      },
      selectPreset(preset) {
        if (preset === "all") {
          this.selectedTables = this.tables.map((item) => item.key);
        } else if (preset === "none") {
          this.selectedTables = [];
        } else if (preset === "core") {
          const coreSet = new Set([
            "charac_info",
            "charac_stat",
            "inventory",
            "skill",
            "charac_inven_expand",
            "charac_quest_ref",
            "user_items",
            "creature_items",
          ]);
          this.selectedTables = this.tables
            .filter((item) => coreSet.has(item.table) || coreSet.has(item.key))
            .map((item) => item.key);
        } else {
          this.selectedTables = this.tables.filter((item) => item.default).map((item) => item.key);
        }
      },
      async onSelectBackupRow(row) {
        if (!row || !row.path) return;
        this.currentFile = row.path;
        await this.inspectFile(row.path);
      },
      async inspectFile(path) {
        if (!path) {
          this.inspectInfo = null;
          return;
        }
        this.inspecting = true;
        try {
          const info = await window.gmApi.call("char_backup_inspect", path);
          if (this.currentFile === path) {
            this.inspectInfo = info || null;
          }
        } catch (err) {
          if (this.currentFile === path) {
            this.inspectInfo = { error: U.errText(err) };
          }
        } finally {
          this.inspecting = false;
        }
      },
      async doBackup() {
        if (!U.requireChar(this.current)) return;
        this.busy = true;
        try {
          const data = await window.gmApi.call("char_backup_now", this.current.cno);
          U.toast("success", "已备份 " + ((data && data.name) || ""));
          await this.reload();
          if (data && data.path) {
            this.currentFile = data.path;
            await this.inspectFile(data.path);
          }
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.busy = false;
        }
      },
      async pickFile() {
        try {
          const data = await window.gmApi.call("char_backup_pick");
          if (!data || data.cancelled || !data.path) return;
          this.currentFile = data.path;
          await this.inspectFile(data.path);
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async doRestore() {
        if (!U.requireChar(this.current)) return;
        if (!this.currentFile) {
          U.toast("warning", "请先选择备份文件");
          return;
        }
        if (!this.selectedTables.length) {
          U.toast("warning", "请勾选要还原的表");
          return;
        }
        const ok = await U.confirm(
          "将把备份还原到当前角色 " +
            U.formatChar(this.current) +
            "（勾选 " +
            this.selectedTables.length +
            " 张表）。" +
            (this.keepTargetName ? "\n将保留目标角色当前名称。" : "\n将连带覆盖角色名（若重名会自动加后缀）。") +
            (this.safetyBackup ? "\n执行前会自动为目标角色生成安全备份。" : ""),
          "角色还原",
          "warning"
        );
        if (!ok) return;
        this.busy = true;
        try {
          const data = await window.gmApi.call(
            "char_backup_restore",
            this.current.cno,
            this.currentFile,
            this.selectedTables,
            this.targetUid ? Number(this.targetUid) : null,
            !this.safetyBackup,
            this.keepTargetName
          );
          U.toast("success", (data && data.message) || "还原完成");
          await this.reload();
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.busy = false;
        }
      },
      async removeFile(row) {
        const ok = await U.confirm("删除备份 " + row.name + "？", "删除", "error");
        if (!ok) return;
        try {
          await window.gmApi.call("char_backup_delete", row.path);
          if (this.currentFile === row.path) {
            this.currentFile = "";
            this.inspectInfo = null;
          }
          U.toast("success", "已删除");
          await this.reload();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async openDir() {
        try {
          await window.gmApi.call("char_backup_open_dir");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      // ---------------- 角色克隆 ----------------
      async hydrateRole(slot, cno) {
        if (!this.info || !this.info.db_connected || !cno) return;
        try {
          const brief = await window.gmApi.call("char_clone_brief", Number(cno));
          if (slot === "src") this.cloneSrc = brief;
          else this.cloneDst = brief;
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      fillCurrent(slot) {
        if (!U.requireChar(this.current)) return;
        this.hydrateRole(slot, this.current.cno);
      },
      swapCloneRoles() {
        const tmp = this.cloneSrc;
        this.cloneSrc = this.cloneDst;
        this.cloneDst = tmp;
      },
      async searchCloneChars() {
        if (!U.requireDb(this.info)) return;
        const kw = String(this.cloneKeyword || "").trim();
        this.cloneSearching = true;
        try {
          const data = await window.gmApi.call("search_characters", kw, this.cloneSearchType, 40, 0, "characters");
          this.cloneResults = (data && data.characters) || [];
          if (!this.cloneResults.length) {
            U.toast("info", "没有找到匹配的角色");
          }
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.cloneSearching = false;
        }
      },
      assignSearchRow(slot, row) {
        if (!row) return;
        const cno = row.charac_no || row.cno;
        if (!cno) return;
        this.hydrateRole(slot, cno);
      },
      async doClone() {
        if (!U.requireDb(this.info)) return;
        if (!this.cloneSrc || !this.cloneDst) {
          U.toast("warning", "请先指定参照源角色与被覆盖目标角色");
          return;
        }
        if (Number(this.cloneSrc.cno) === Number(this.cloneDst.cno)) {
          U.toast("warning", "源角色与目标角色不能是同一个角色");
          return;
        }
        if (!this.selectedTables.length) {
          U.toast("warning", "请先在右侧勾选要克隆的表");
          return;
        }
        const msg =
          "确认执行角色克隆？\n" +
          "参照源：" + this.cloneSrc.name + " (CID " + this.cloneSrc.cno + ")\n" +
          "被覆盖：" + this.cloneDst.name + " (CID " + this.cloneDst.cno + ")\n" +
          "范围：" + this.selectedTables.length + " 张数据表\n" +
          (this.keepTargetName ? "· 将保留目标角色当前名称\n" : "· 将覆盖目标角色名（重名自动加后缀）\n") +
          (this.safetyBackup ? "· 覆盖前会自动生成安全备份" : "· 注意：已关闭安全备份！");
        const ok = await U.confirm(msg, "确认克隆角色", "warning");
        if (!ok) return;
        this.busy = true;
        try {
          const data = await window.gmApi.call(
            "char_clone_execute",
            this.cloneSrc.cno,
            this.cloneDst.cno,
            this.selectedTables,
            this.keepTargetName,
            this.safetyBackup
          );
          U.toast("success", (data && data.message) || "角色克隆完成");
          await this.hydrateRole("dst", this.cloneDst.cno);
          if (this.safetyBackup) await this.reload();
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.busy = false;
        }
      },
    },
    template: `
      <div class="ops-workspace account-workspace page-char-backup">
        <div class="ops-bar">
          <div class="cb-mode-tabs">
            <button class="cb-mode-btn" :class="{ active: mode === 'backup' }" type="button" @click="mode = 'backup'">角色备份与还原</button>
            <button class="cb-mode-btn" :class="{ active: mode === 'clone' }" type="button" @click="mode = 'clone'">角色克隆</button>
          </div>
          <span class="cb-target" :class="{ warn: !hasChar(current) }">{{ targetText }}</span>
          <span class="spacer"></span>
          <template v-if="mode === 'backup'">
            <button class="btn primary" type="button" :disabled="busy" @click="doBackup">备份当前角色</button>
            <button class="btn" type="button" :disabled="busy || !currentFile" @click="doRestore">还原到当前角色</button>
          </template>
          <template v-else>
            <button class="btn primary" type="button" :disabled="!canClone" @click="doClone">
              {{ busy ? '正在克隆…' : '执行克隆（事务保护）' }}
            </button>
          </template>
        </div>

        <div class="ops-split" v-loading="loading">
          <div class="ops-pane wide" v-if="mode === 'backup'">
            <div class="pane-head cb-pane-head">
              <span>本地角色备份</span>
              <span class="cb-count" v-if="files.length">共 {{ files.length }} 份</span>
              <span class="spacer"></span>
              <button class="btn mini-btn" type="button" @click="pickFile">选择文件</button>
              <button class="btn mini-btn" type="button" @click="openDir">打开目录</button>
              <button class="btn mini-btn" type="button" @click="reload">刷新</button>
            </div>
            <div class="ops-table">
              <gm-table :data="files" height="100%" highlight-current-row @row-click="onSelectBackupRow">
                <gm-col label="文件名" min-width="210" show-overflow-tooltip>
                  <template #default="{ row }">
                    <span>{{ row.name }}</span>
                    <span v-if="row.is_safety" class="cb-badge-safe">安全备份</span>
                  </template>
                </gm-col>
                <gm-col prop="mtime_text" label="备份时间" width="152" />
                <gm-col label="大小" width="84" align="right">
                  <template #default="{ row }">{{ formatSize(row.size) }}</template>
                </gm-col>
                <gm-col label="操作" width="80" align="center">
                  <template #default="{ row }">
                    <button class="btn mini-btn danger" type="button" @click.stop="removeFile(row)">删除</button>
                  </template>
                </gm-col>
              </gm-table>
            </div>
            <div class="cb-inspect-card" v-loading="inspecting">
              <template v-if="inspectInfo && !inspectInfo.error">
                <div class="cb-inspect-head">
                  <span class="cb-inspect-title">{{ inspectInfo.source_name || ('CID ' + inspectInfo.source_cno) }}</span>
                  <span class="cb-chip">CID {{ inspectInfo.source_cno }}</span>
                  <span class="cb-chip">UID {{ inspectInfo.source_uid }}</span>
                  <span class="cb-chip" v-if="inspectInfo.source_lev">Lv.{{ inspectInfo.source_lev }}</span>
                  <span class="cb-chip">{{ inspectInfo.table_count }} 表 / {{ inspectInfo.total_rows }} 行</span>
                  <span class="spacer"></span>
                  <span class="cb-inspect-time">{{ inspectInfo.created_at }}</span>
                </div>
                <div class="cb-inspect-tags">
                  <span class="cb-table-tag" v-for="t in (inspectInfo.tables || [])" :key="t.key">
                    {{ t.title || t.key }} ({{ t.rows }})
                  </span>
                </div>
              </template>
              <div v-else-if="inspectInfo && inspectInfo.error" class="cb-selected warn">
                读取备份信息失败：{{ inspectInfo.error }}
              </div>
              <div v-else class="cb-selected empty" :title="currentFile">
                {{ currentFile ? ('已选：' + currentFile) : '点击左侧任意备份文件可预览角色快照详情，或点「选择文件」从磁盘导入' }}
              </div>
            </div>
          </div>

          <div class="ops-pane wide clone-workspace" v-else>
            <div class="clone-pair-row">
              <div class="clone-role-card src">
                <div class="clone-card-head">
                  <span class="clone-role-badge src">参照源角色 A</span>
                  <span class="spacer"></span>
                  <button class="btn mini-btn" type="button" :disabled="!hasChar(current)" @click="fillCurrent('src')">填入当前角色</button>
                </div>
                <div class="clone-card-body" v-if="cloneSrc">
                  <div class="clone-role-name">
                    <span>{{ cloneSrc.name }}</span>
                    <span class="cb-chip">Lv.{{ cloneSrc.lev }}</span>
                    <span class="cb-chip on" v-if="cloneSrc.online">在线</span>
                  </div>
                  <div class="clone-role-meta">CID {{ cloneSrc.cno }} · UID {{ cloneSrc.uid }} ({{ cloneSrc.account || '—' }}) · {{ cloneSrc.job_name }}</div>
                </div>
                <div class="clone-card-empty" v-else>点击上方「填入当前角色」，或在下方搜索并设为源角色</div>
              </div>

              <div class="clone-swap-col">
                <button class="btn clone-swap-btn" type="button" title="互换源角色与目标角色" :disabled="!cloneSrc && !cloneDst" @click="swapCloneRoles">⇄</button>
              </div>

              <div class="clone-role-card dst">
                <div class="clone-card-head">
                  <span class="clone-role-badge dst">被覆盖目标 B</span>
                  <span class="spacer"></span>
                  <button class="btn mini-btn" type="button" :disabled="!hasChar(current)" @click="fillCurrent('dst')">填入当前角色</button>
                </div>
                <div class="clone-card-body" v-if="cloneDst">
                  <div class="clone-role-name">
                    <span>{{ cloneDst.name }}</span>
                    <span class="cb-chip">Lv.{{ cloneDst.lev }}</span>
                    <span class="cb-chip on" v-if="cloneDst.online">在线</span>
                  </div>
                  <div class="clone-role-meta">CID {{ cloneDst.cno }} · UID {{ cloneDst.uid }} ({{ cloneDst.account || '—' }}) · {{ cloneDst.job_name }}</div>
                </div>
                <div class="clone-card-empty" v-else>点击上方「填入当前角色」，或在下方搜索并设为被覆盖角色</div>
              </div>
            </div>

            <div class="clone-finder">
              <div class="pane-head cb-pane-head clone-finder-bar">
                <span>快速查找角色</span>
                <select class="clone-select" v-model="cloneSearchType">
                  <option value="charac_name">角色名</option>
                  <option value="account">账号名</option>
                  <option value="uid">UID</option>
                  <option value="cid">角色 CID</option>
                </select>
                <input class="clone-search-input" type="text" v-model="cloneKeyword" placeholder="输入关键字或留空查最近角色" @keydown.enter.prevent="searchCloneChars">
                <button class="btn mini-btn primary" type="button" :disabled="cloneSearching" @click="searchCloneChars">
                  {{ cloneSearching ? '查找中…' : '查询' }}
                </button>
              </div>
              <div class="ops-table clone-results-table" v-loading="cloneSearching">
                <gm-table :data="cloneResults" height="100%" empty-text="输入角色名 / 账号 / UID / CID 点击查询，也可直接点卡片右上角「填入当前角色」">
                  <gm-col prop="charac_no" label="CID" width="76" />
                  <gm-col prop="charac_name" label="角色名" min-width="120" show-overflow-tooltip />
                  <gm-col prop="accountname" label="账号" min-width="100" show-overflow-tooltip />
                  <gm-col prop="lev" label="Lv" width="54" align="center" />
                  <gm-col label="操作" width="168" align="center">
                    <template #default="{ row }">
                      <button class="btn mini-btn" type="button" @click="assignSearchRow('src', row)">设为源 A</button>
                      <button class="btn mini-btn primary" type="button" @click="assignSearchRow('dst', row)">设为目标 B</button>
                    </template>
                  </gm-col>
                </gm-table>
              </div>
            </div>
          </div>

          <div class="pane-split-handle vertical" title="拖动调整表配置栏宽度" @mousedown.prevent="startSideResize"></div>

          <div class="ops-pane cb-side" :style="{ width: sideW + 'px', minWidth: '220px', flex: '0 0 auto' }">
            <div class="pane-head cb-pane-head">
              <span>{{ mode === 'clone' ? '克隆表范围' : '还原表' }}</span>
              <span class="cb-count">已勾 {{ selectedTables.length }}/{{ tables.length }}</span>
              <span class="spacer"></span>
              <button class="btn mini-btn" type="button" @click="selectPreset('core')" title="只选角色核心信息/属性/背包/技能/时装/宠物">核心</button>
              <button class="btn mini-btn" type="button" @click="selectPreset('all')">全选</button>
              <button class="btn mini-btn" type="button" @click="selectPreset('none')">清空</button>
            </div>
            <div class="ops-form cb-tables">
              <label class="check" v-for="item in tables" :key="item.key" :class="kindClass(item.kind)">
                <input type="checkbox" :value="item.key" v-model="selectedTables">
                {{ item.title }}
              </label>
            </div>
            <div class="cb-legend">
              <span class="tag-risk">■ 账号共享</span>
              <span class="tag-danger">■ 高风险</span>
            </div>
            <div class="ops-form cb-options">
              <label class="cb-opt-check">
                <input type="checkbox" v-model="keepTargetName">
                保留目标角色当前名称
              </label>
              <label class="cb-opt-check">
                <input type="checkbox" v-model="safetyBackup">
                覆盖前自动为目标生成安全备份
              </label>
              <label class="row" v-if="mode === 'backup'"><span>目标 UID</span><input v-model="targetUid" placeholder="空=自动"></label>
              <div class="cb-note">全流程使用 MySQL 事务 + 零日期兼容 + 字段交集写入，任何表失败自动回滚。</div>
            </div>
          </div>
        </div>
      </div>
    `,
  };

  window.PageEvent = {
    name: "page-event",
    props: ["info"],
    data() {
      return {
        loading: false,
        events: [],
        running: [],
        eventId: 0,
        para1: 0,
        para2: 0,
      };
    },
    computed: {
      selectedExplain() {
        const found = this.events.find((item) => item.event_id === Number(this.eventId));
        return found ? found.explain : "";
      },
    },
    mounted() {
      this.reload();
    },
    methods: {
      async reload() {
        if (!U.requireDb(this.info)) return;
        this.loading = true;
        try {
          const available = await window.gmApi.call("event_list_available");
          this.events = (available && available.events) || [];
          const running = await window.gmApi.call("event_list_running");
          this.running = (running && running.running) || [];
          if (!this.eventId && this.events.length) this.eventId = this.events[0].event_id;
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.loading = false;
        }
      },
      async add() {
        if (!this.eventId) {
          U.toast("warning", "请选择活动");
          return;
        }
        try {
          const data = await window.gmApi.call("event_add", Number(this.eventId), Number(this.para1 || 0), Number(this.para2 || 0));
          U.toast("success", (data && data.message) || "已添加");
          await this.reload();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async remove(row) {
        const ok = await U.confirm("删除活动 " + (row.explain || row.event_id) + "？需要重启游戏服生效。", "删除活动");
        if (!ok) return;
        try {
          await window.gmApi.call("event_delete", row.log_id);
          U.toast("success", "已删除");
          await this.reload();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
    },
    template: `
      <div class="ops-workspace page-event" v-loading="loading">
        <div class="ops-bar ev-bar">
          <label class="ev-field ev-field-main">
            <span>选择活动</span>
            <select v-model.number="eventId">
              <option v-for="item in events" :key="item.event_id" :value="item.event_id">{{ item.event_id }} · {{ item.explain || item.name }}</option>
            </select>
          </label>
          <label class="ev-field ev-field-num">
            <span>参数 1</span>
            <input type="number" v-model.number="para1" title="参数1">
          </label>
          <label class="ev-field ev-field-num">
            <span>参数 2</span>
            <input type="number" v-model.number="para2" title="参数2">
          </label>
          <button class="btn primary" type="button" @click="add">＋ 添加活动</button>
          <button class="btn" type="button" @click="reload">刷新列表</button>
        </div>
        <div class="ops-hint">{{ selectedExplain || '选择活动后可配置参数；修改后通常需要重启游戏服务器才会生效。' }}</div>
        <div class="ops-table">
          <gm-table :data="running" height="100%" empty-text="当前没有进行中的活动">
            <gm-col prop="log_id" label="日志ID" width="90" />
            <gm-col prop="event_id" label="活动ID" width="90" />
            <gm-col prop="explain" label="活动描述" min-width="220" show-overflow-tooltip />
            <gm-col prop="para1" label="参数1" width="90" />
            <gm-col prop="para2" label="参数2" width="90" />
            <gm-col label="操作" width="96" align="center">
              <template #default="{ row }">
                <button class="btn mini-btn danger" type="button" @click="remove(row)">删除</button>
              </template>
            </gm-col>
          </gm-table>
        </div>
      </div>
    `,
  };

  window.PageServer = {
    name: "page-server",
    props: ["info"],
    data() {
      return {
        loading: false,
        busy: false,
        starting: false,
        uploadingPvf: false,
        sideW: 330,
        form: { host: "", port: 22, user: "root", password: "", key_path: "", start_cmd: "", stop_cmd: "", connected: false },
        cmd: "ls",
        log: "",
        logSince: 0,
        pulling: false,
      };
    },
    computed: {
      statusLabel() {
        if (!this.form.connected) return "未连接";
        if (this.starting) return "已发送启动命令，右侧看日志";
        return "已连接";
      },
    },
    mounted() {
      this.load();
    },
    activated() {
      if (this.form.connected) this.startPoll();
    },
    deactivated() {
      this.stopPoll();
    },
    beforeUnmount() {
      this.stopPoll();
    },
    methods: {
      appendLog(text) {
        if (!text) return;
        this.log = (this.log ? this.log + "\n" : "") + text;
        const parts = this.log.split("\n");
        if (parts.length > 300) this.log = parts.slice(-300).join("\n");
        this.$nextTick(this.scrollLog);
      },
      scrollLog() {
        const el = this.$refs.logBox;
        if (el) el.scrollTop = el.scrollHeight;
      },
      startPoll() {
        U.startTimer(this, "log", this.pullLog, 1000);
        this.pullLog();
      },
      stopPoll() {
        U.stopTimer(this, "log");
      },
      async pullLog() {
        if (this.pulling) return;
        this.pulling = true;
        try {
          const data = await window.gmApi.call("server_poll_log", this.logSince);
          const lines = (data && data.lines) || [];
          if (lines.length) this.appendLog(lines.join("\n"));
          if (data && data.next != null) this.logSince = data.next;
          else if (lines.length) this.logSince = this.logSince + lines.length;
          this.starting = !!(data && data.starting);
          if (data && data.connected === false) this.form.connected = false;
        } catch (err) {
          /* 轮询失败不打断页面 */
        } finally {
          this.pulling = false;
        }
      },
      async load() {
        this.loading = true;
        try {
          const data = await window.gmApi.call("server_get_form");
          Object.assign(this.form, data || {});
          if (this.form.connected) this.startPoll();
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.loading = false;
        }
      },
      async pickKey() {
        try {
          const data = await window.gmApi.call("server_pick_key");
          if (!data || data.cancelled || !data.path) return;
          this.form.key_path = data.path;
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async connect() {
        this.busy = true;
        try {
          const data = await window.gmApi.call(
            "server_connect",
            this.form.host,
            Number(this.form.port || 22),
            this.form.user,
            this.form.password,
            this.form.key_path
          );
          this.form.connected = true;
          this.starting = false;
          U.toast("success", (data && data.message) || "服务器已连接");
          this.startPoll();
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.busy = false;
        }
      },
      async disconnect() {
        this.stopPoll();
        this.starting = false;
        try {
          await window.gmApi.call("server_disconnect");
          this.form.connected = false;
          this.appendLog("服务器已断开");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async run(kind) {
        if (!this.form.connected) {
          U.toast("warning", "请先连接服务器");
          return;
        }
        try {
          await window.gmApi.call("server_save_form", this.form);
          const data = kind
            ? await window.gmApi.call("server_run_script", kind)
            : await window.gmApi.call("server_run_cmd", this.cmd);
          this.starting = !!(data && data.running);
          this.startPoll();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async copyLog() {
        try {
          await U.copyText(this.log || "");
          U.toast("success", "日志已复制");
        } catch (err) {
          U.toast("error", U.errText(err) || "复制失败");
        }
      },
      startSideResize(event) {
        U.startSplitDrag({
          event,
          axis: "x",
          min: 220,
          max: 520,
          startSize: this.sideW,
          onMove: (v) => { this.sideW = v; },
        });
      },
      async uploadPvf() {
        if (this.uploadingPvf) return;
        this.uploadingPvf = true;
        try {
          await window.gmApi.call("server_save_form", this.form);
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
    },
    template: `
      <div class="page-server" v-loading="loading">
        <div class="srv-head">
          <div class="srv-status" :class="{ on: form.connected, starting: starting }">
            <span class="srv-dot"></span>
            <div class="srv-status-text">
              <span class="srv-status-main">{{ statusLabel }}</span>
              <span class="srv-status-sub">{{ form.host ? (form.user + '@' + form.host + ':' + form.port) : '还没配置服务器地址' }}</span>
            </div>
          </div>
          <div class="srv-head-actions">
            <button class="btn primary" type="button" :disabled="busy || form.connected" @click="connect">连接</button>
            <button class="btn" type="button" :disabled="!form.connected" @click="disconnect">断开</button>
            <span class="srv-sep"></span>
            <button class="btn enable" type="button" :disabled="!form.connected || starting" @click="run('start')">启动</button>
            <button class="btn danger" type="button" :disabled="!form.connected" @click="run('stop')">停止</button>
            <button class="btn" type="button" :disabled="!form.connected" @click="run('restart')">重启</button>
            <button class="btn" type="button" :disabled="uploadingPvf" title="上传本地 Script.pvf 覆盖服务端 /home/neople/game/Script.pvf" @click="uploadPvf">{{ uploadingPvf ? '上传中...' : '上传 PVF' }}</button>
          </div>
        </div>

        <div class="srv-body">
          <div class="srv-side" :style="{ width: sideW + 'px', minWidth: '220px', flex: '0 0 auto' }">
            <div class="srv-card">
              <div class="srv-card-title">连接配置</div>
              <div class="srv-grid-2">
                <label class="srv-row srv-row-ip"><span>IP</span><input v-model="form.host" placeholder="192.168.x.x"></label>
                <label class="srv-row srv-row-port"><span>端口</span><input v-model.number="form.port"></label>
              </div>
              <div class="srv-grid-2">
                <label class="srv-row"><span>用户</span><input v-model="form.user"></label>
                <label class="srv-row"><span>密码</span><input type="password" v-model="form.password" placeholder="密钥可空"></label>
              </div>
              <label class="srv-row">
                <span>密钥</span>
                <input v-model="form.key_path" placeholder="可选 PEM/PPK 私钥路径">
                <button class="btn" type="button" @click="pickKey">浏览</button>
              </label>
            </div>
            <div class="srv-card">
              <div class="srv-card-title">启停脚本</div>
              <label class="srv-row"><span>启动</span><input v-model="form.start_cmd" placeholder="sh /root/run"></label>
              <label class="srv-row"><span>停止</span><input v-model="form.stop_cmd"></label>
              <div class="srv-note">启动走 sh /root/run，只回成功/失败几行，不会把启动日志整段塞进窗口。</div>
            </div>
            <div class="srv-card">
              <div class="srv-card-title">自定义命令</div>
              <div class="srv-cmd">
                <span class="srv-cmd-prefix">$</span>
                <input v-model="cmd" @keydown.enter="run('')" placeholder="输入命令，回车执行">
                <button class="btn primary" type="button" :disabled="!form.connected" @click="run('')">执行</button>
              </div>
            </div>
          </div>

          <div class="pane-split-handle vertical" title="拖动调整配置栏宽度" @mousedown.prevent="startSideResize"></div>

          <div class="srv-term">
            <div class="srv-term-head">
              <span class="srv-term-dots"><i></i><i></i><i></i></span>
              <span class="srv-term-title">终端输出</span>
              <button class="btn" type="button" :disabled="!log" @click="log = ''">清空</button>
              <button class="btn" type="button" :disabled="!log" @click="copyLog">复制日志</button>
            </div>
            <textarea
              ref="logBox"
              class="srv-log"
              readonly
              placeholder="先连接服务器。终端输出只留在本页，不会进底部操作日志。"
              :value="log"
            ></textarea>
          </div>
        </div>
      </div>
    `,
  };

  window.PageQuest = {
    name: "page-quest",
    mixins: [opsMixin],
    props: ["info", "current"],
    data() {
      return {
        loading: false,
        busy: false,
        sideW: 290,
        keyword: "",
        skipText: "2102,2104,2105,2108,2109,2110,2111,2112",
        catalog: [],
        selected: [],
        status: { completed: 0, size: 0, pvf_loaded: false },
      };
    },
    computed: {
      targetText() {
        return U.formatTarget(this.current, "请先在账号管理里选中角色");
      },
      skipIds() {
        return this.skipText.split(/[,，\s]+/).map((item) => Number(item)).filter((item) => item > 0);
      },
    },
    watch: {
      "current.cno"() {
        if (this._isActive === false) {
          this._needsReload = true;
          return;
        }
        this.loadStatus();
      },
    },
    mounted() {
      this._isActive = true;
      this.loadStatus();
      this.search();
    },
    activated() {
      this._isActive = true;
      if (this._needsReload) {
        this._needsReload = false;
        this.loadStatus();
      }
    },
    deactivated() {
      this._isActive = false;
    },
    methods: {
      async loadStatus() {
        if (!this.info.db_connected || !U.hasChar(this.current)) {
          this.status = { completed: 0, size: 0, pvf_loaded: !!(this.info && this.info.pvf_loaded) };
          return;
        }
        try {
          this.status = await window.gmApi.call("quest_status", this.current.cno);
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async search() {
        this.loading = true;
        try {
          const data = await window.gmApi.call("quest_catalog", this.keyword, 500);
          this.catalog = (data && data.items) || [];
          if (data && data.pvf_loaded === false) U.toast("warning", "还没加载 PVF，无法列出任务总表");
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.loading = false;
        }
      },
      async completeFiltered() {
        if (!U.requireChar(this.current) || !U.requirePvf(this.info)) return;
        const ok = await U.confirm("按当前筛选把任务总表写入 clear_quest=1？会跳过右侧排除 ID。", "一键完成");
        if (!ok) return;
        this.busy = true;
        try {
          const data = await window.gmApi.call("quest_complete_filtered", this.current.cno, this.keyword, this.skipIds);
          U.toast("success", "已写入 " + ((data && data.changed) || 0) + " 个任务");
          await this.loadStatus();
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.busy = false;
        }
      },
      async completeSelected() {
        if (!U.requireChar(this.current)) return;
        if (!this.selected.length) {
          U.toast("warning", "请先勾选任务");
          return;
        }
        this.busy = true;
        try {
          const data = await window.gmApi.call("quest_complete_ids", this.current.cno, this.selected, 1);
          U.toast("success", "已完成 " + ((data && data.changed) || 0) + " 个");
          await this.loadStatus();
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.busy = false;
        }
      },
      async resetAll() {
        if (!U.requireChar(this.current)) return;
        const ok = await U.confirm("清空该角色全部 clear_quest 完成标记？", "重置任务", "warning");
        if (!ok) return;
        this.busy = true;
        try {
          await window.gmApi.call("quest_reset_all", this.current.cno);
          U.toast("success", "已重置");
          await this.loadStatus();
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.busy = false;
        }
      },
      startSideResize(event) {
        U.startSplitDrag({
          event,
          axis: "x",
          reverse: true,
          min: 190,
          max: 500,
          startSize: this.sideW,
          onMove: (v) => { this.sideW = v; },
        });
      },
    },
    template: `
      <div class="ops-workspace">
        <div class="ops-bar">
          <span class="search-label">任务</span>
          <input v-model="keyword" placeholder="筛选任务名 / ID" @keydown.enter="search">
          <button class="btn" type="button" @click="search">查询总表</button>
          <button class="btn primary" type="button" :disabled="busy" @click="completeFiltered">筛选后一键完成</button>
          <button class="btn" type="button" :disabled="busy" @click="completeSelected">完成勾选</button>
          <button class="btn" type="button" :disabled="busy" @click="resetAll">清空完成标记</button>
        </div>
        <div class="ops-hint" :class="{ warn: !hasChar(current) }">
          {{ targetText }} · 已完成 {{ status.completed || 0 }} / blob {{ status.size || 0 }}
        </div>
        <div class="ops-split">
          <div class="ops-pane wide" v-loading="loading">
            <div class="ops-table">
              <gm-table :data="catalog" height="100%" @selection-change="rows => selected = rows.map(r => r.id)">
                <gm-col type="selection" width="42" />
                <gm-col prop="id" label="任务ID" width="100" />
                <gm-col prop="name" label="名称" min-width="200" show-overflow-tooltip />
              </gm-table>
            </div>
          </div>
          <div class="pane-split-handle vertical" title="拖动调整排除栏宽度" @mousedown.prevent="startSideResize"></div>
          <div class="ops-pane side quest-side" :style="{ width: sideW + 'px', minWidth: '190px', flex: '0 0 auto' }">
            <div class="pane-head cb-pane-head">
              <span>排除任务 ID</span>
              <span class="pane-count">{{ skipIds.length }} 项</span>
            </div>
            <div class="ops-form">
              <textarea v-model="skipText" placeholder="转职任务等默认跳过，逗号或换行分隔"></textarea>
              <p class="ops-hint">只改 clear_quest，不碰 play_1~20。排除 ID 默认来自转职任务屏蔽表，可按需增删。</p>
            </div>
          </div>
        </div>
      </div>
    `,
  };

  window.PageCrash = {
    name: "page-crash",
    props: ["info", "current"],
    data() {
      return {
        items: [],
        selected: [],
        charFilter: "",
        channelBefore: "",
        itemSince: 0,
        pulling: false,
        job: {
          running: false,
          kind: "",
          state: "idle",
          phase: "",
          current: 0,
          total: 0,
          percent: 0,
          found: 0,
          deleted: 0,
          failed: 0,
          speed: 0,
          eta: 0,
          message: "",
          error: "",
        },
      };
    },
    computed: {
      targetText() {
        return U.formatTarget(this.current, "请先在账号管理里选中角色或账号");
      },
      busy() {
        return !!this.job.running;
      },
      progressText() {
        // 进度条文案走共用函数（与全服搜索同一份）
        return U.jobProgressText(this.job, { busy: this.busy, found: this.job.found || this.items.length });
      },
      charOptions() {
        const map = new Map();
        this.items.forEach((row) => {
          const key = String(row.cno || 0);
          if (!map.has(key)) {
            map.set(key, { cno: key, name: row.name || key, crash: 0, other: 0 });
          }
          const hit = map.get(key);
          if (row.severity === "crash") hit.crash += 1;
          else hit.other += 1;
        });
        return Array.from(map.values()).sort((a, b) => b.crash - a.crash || b.other - a.other);
      },
      crashChars() {
        return this.charOptions.filter((item) => item.crash > 0).length;
      },
      visibleItems() {
        if (!this.charFilter) return this.items;
        return this.items.filter((row) => String(row.cno || 0) === this.charFilter);
      },
    },
    mounted() {
      this.pullJob();
    },
    activated() {
      if (this.job.running) this.startPoll();
      this.pullJob();
    },
    deactivated() {
      this.stopPoll();
    },
    beforeUnmount() {
      this.stopPoll();
    },
    methods: {
      startPoll() {
        U.startTimer(this, "job", this.pullJob, 280);
      },
      stopPoll() {
        U.stopTimer(this, "job");
      },
      applyJob(data) {
        if (!data) return;
        const keys = ["running", "kind", "state", "phase", "current", "total", "percent", "found", "deleted", "failed", "speed", "eta", "message", "error"];
        keys.forEach((key) => {
          if (data[key] != null) this.job[key] = data[key];
        });
        const incoming = data.items || [];
        if (data.kind === "scan" && incoming.length) this.items = this.items.concat(incoming);
        if (data.item_next != null) this.itemSince = data.item_next;
        if (data.found != null && data.kind === "scan") this.job.found = data.found;
        if (data.kind === "apply" && data.state === "done" && data.phase === "done") {
          this.items = [];
          this.selected = [];
        }
        if (data.running) this.startPoll();
        else this.stopPoll();
      },
      async pullJob() {
        if (this.pulling) return;
        this.pulling = true;
        try {
          const data = await window.gmApi.call("crash_poll_job", this.itemSince);
          this.applyJob(data);
        } catch (err) {
          /* 轮询失败不打断 */
        } finally {
          this.pulling = false;
        }
      },
      async scan(scope) {
        if (this.busy) return;
        if (!U.requireDb(this.info) || !U.requirePvf(this.info)) return;
        if (scope === "char" && !U.requireChar(this.current)) return;
        if (scope === "account" && !U.requireAccount(this.current)) return;
        if (scope === "all") {
          const ok = await U.confirm(
            "全服扫描会先更新本地物品索引：第一次只把背包/仓库/账号仓整表拷到本机再拆包（不对生产库逐角色查询）；之后按变更增量。确认继续？",
            "全服扫描",
            "warning"
          );
          if (!ok) return;
        }
        this.items = [];
        this.selected = [];
        this.charFilter = "";
        this.itemSince = 0;
        try {
          const data = await window.gmApi.call(
            "crash_start_scan",
            scope,
            this.current.uid || 0,
            this.current.cno || 0
          );
          this.applyJob(data);
          this.startPoll();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async apply(all) {
        if (this.busy) return;
        const rows = all ? this.visibleItems : this.selected;
        if (!rows.length) {
          U.toast("warning", "没有要处理的记录");
          return;
        }
        const crash = rows.filter((row) => row.severity === "crash").length;
        const ok = await U.confirm(
          "将处理 " + rows.length + " 条（其中会炸登录 " + crash + " 条）。"
          + "能改的改：清脏空槽、削数量、解封装、改类型、移正槽、裁掉超出栏位上限的格子、重写压缩头、修正栏位容量；"
          + "PVF 里没有的物品、解不开的压缩包和挪不走的格子才删除/重置。先做角色安全备份，在线角色会跳过。",
          "修复炸角色",
          "error"
        );
        if (!ok) return;
        try {
          const data = await window.gmApi.call("crash_start_apply", rows, true);
          this.applyJob(data);
          this.startPoll();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      itemRowClass({ row }) {
        if (row && row.severity === "crash") return "crash-row";
        if (row && (row.severity === "warn" || row.severity === "gameplay")) return "soft-row";
        return "";
      },
      async fixChannel() {
        if (this.busy) return;
        if (!U.requireDb(this.info)) return;
        const text = String(this.channelBefore || "").trim();
        if (!text) {
          U.toast("warning", "请填写登录时间上限");
          return;
        }
        const ok = await U.confirm(
          "把登录时间晚于「" + text + "」的账号全部拨回这个时间。这是合区修完镶嵌之后处理频道爆炸的那一步。日期按本机时间理解。",
          "回拨登录时间",
          "error"
        );
        if (!ok) return;
        try {
          const data = await window.gmApi.call("crash_rewind_login", text);
          U.toast("success", (data && data.message) || "已回拨");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async cancel() {
        try {
          const data = await window.gmApi.call("crash_cancel_job");
          this.applyJob(data);
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
    },
    template: `
      <div class="ops-workspace danger page-crash">
        <div class="crash-header">
          <div class="ops-bar crash-bar-primary">
            <span class="search-label">炸角色扫描与修复</span>
            <button class="btn primary" type="button" :disabled="busy" @click="scan('char')">扫描当前角色</button>
            <button class="btn" type="button" :disabled="busy" @click="scan('account')">扫描当前账号</button>
            <button class="btn" type="button" :disabled="busy" @click="scan('all')">扫描全服</button>
            <span class="bar-sep"></span>
            <button class="btn" type="button" :disabled="busy || !selected.length" @click="apply(false)">修复勾选 ({{ selected.length }})</button>
            <button class="btn danger" type="button" :disabled="busy || !visibleItems.length" @click="apply(true)">修复当前列表</button>
            <button class="btn" type="button" :disabled="!busy" @click="cancel">取消</button>
          </div>
          <div class="ops-bar crash-bar-secondary">
            <label class="crash-inline-field">
              <span>角色过滤</span>
              <select v-model="charFilter" :disabled="busy">
                <option value="">全部角色（{{ charOptions.length }} 人，会炸 {{ crashChars }}）</option>
                <option v-for="item in charOptions" :key="item.cno" :value="item.cno">{{ item.name }}（{{ item.cno }}）会炸{{ item.crash }} 其他{{ item.other }}</option>
              </select>
            </label>
            <span class="spacer"></span>
            <label class="crash-inline-field">
              <span>频道爆炸回拨</span>
              <input class="channel-before" type="text" v-model="channelBefore" :disabled="busy" placeholder="登录时间上限，如 2025-08-18" />
            </label>
            <button class="btn" type="button" :disabled="busy" @click="fixChannel">回拨登录时间</button>
          </div>
        </div>
        <div class="ops-hint danger">{{ targetText }} · 筛选 {{ visibleItems.length }} / 共 {{ items.length }} 条 · 规则取自服务端源码：DB_LoadInventory 压缩头 / 容量 / 61 字节对齐 / 栏位上限，_verifyItem 逐格校验（0x1562 脏空槽、0x1576 PVF 无此物品、0x159e 数量超上限、0x15f8 跨栏错槽、0x157d·0x15c2·0x15d9·0x15e1 封装冲突 等），任一不过即登录断线（红色）。</div>
        <div class="crash-progress" :class="{ danger: job.kind === 'apply' }" v-if="busy || job.message">
          <div class="crash-progress-bar"><span :style="{ width: (job.percent || 0) + '%' }"></span></div>
          <div class="crash-progress-text">
            <span>{{ progressText }}</span>
            <span class="muted" v-if="job.state === 'done'">完成</span>
            <span class="muted" v-else-if="job.state === 'error'">失败</span>
            <span class="muted" v-else-if="busy">进行中</span>
          </div>
        </div>
        <div class="ops-table">
          <gm-table :data="visibleItems" height="100%" :row-class-name="itemRowClass" @selection-change="rows => selected = rows">
            <gm-col type="selection" width="42" />
            <gm-col prop="severity_zh" label="级别" width="110" />
            <gm-col prop="cno" label="角色" width="90" />
            <gm-col prop="name" label="角色名" width="120" show-overflow-tooltip />
            <gm-col prop="tab" label="栏位" width="90" />
            <gm-col prop="item_name" label="物品" min-width="160" show-overflow-tooltip>
              <template #default="{ row }">
                <span class="item-cell">
                  <item-icon :id="row.item_id" :size="22" />
                  <item-name :id="row.item_id" :name="row.item_name" />
                </span>
              </template>
            </gm-col>
            <gm-col prop="item_id" label="ID" width="90" />
            <gm-col prop="slot" label="格" width="56">
              <template #default="{ row }">{{ row.slot >= 0 ? row.slot : '整栏' }}</template>
            </gm-col>
            <gm-col prop="code_hex" label="校验码" width="80">
              <template #default="{ row }">{{ row.code ? row.code_hex : '' }}</template>
            </gm-col>
            <gm-col prop="action_zh" label="处理" width="110" show-overflow-tooltip />
            <gm-col prop="reason" label="原因" min-width="160" show-overflow-tooltip />
          </gm-table>
        </div>
      </div>
    `,
  };

  window.PageMisc = {
    name: "page-misc",
    mixins: [opsMixin],
    props: ["info", "current"],
    data() {
      return {
        loading: false,
        pvp: { grade: 0, win: 0, pvp_point: 0, win_point: 0 },
        ranks: I.pvpRanks,
      };
    },
    computed: {
      targetText() {
        return U.formatTarget(this.current, "请先在账号管理里选中角色");
      },
    },
    watch: {
      "current.cno"() {
        if (this._isActive === false) {
          this._needsReload = true;
          return;
        }
        this.loadPvp();
      },
    },
    mounted() {
      this._isActive = true;
      this.loadPvp();
    },
    activated() {
      this._isActive = true;
      if (this._needsReload) {
        this._needsReload = false;
        this.loadPvp();
      }
    },
    deactivated() {
      this._isActive = false;
    },
    methods: {
      async loadPvp() {
        if (!this.info.db_connected || !U.hasChar(this.current)) return;
        this.loading = true;
        try {
          const data = await window.gmApi.call("misc_get_pvp", this.current.cno);
          this.pvp.grade = data.grade || 0;
          this.pvp.win = data.win || 0;
          this.pvp.pvp_point = data.pvp_point || 0;
          this.pvp.win_point = data.win_point || 0;
          if (data.ranks && data.ranks.length) this.ranks = data.ranks.map((item) => item.label);
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.loading = false;
        }
      },
      async savePvp() {
        if (!U.requireChar(this.current)) return;
        try {
          await window.gmApi.call(
            "misc_set_pvp",
            this.current.cno,
            Number(this.pvp.grade || 0),
            Number(this.pvp.win || 0),
            Number(this.pvp.pvp_point || 0),
            Number(this.pvp.win_point || 0)
          );
          U.toast("success", "PVP 已保存");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async run(api, needChar, confirmText) {
        if (needChar) {
          if (!U.requireChar(this.current)) return;
        } else if (!U.requireAccount(this.current)) return;
        const ok = await U.confirm(confirmText, "确认");
        if (!ok) return;
        try {
          const data = await window.gmApi.call(api, needChar ? this.current.cno : this.current.uid);
          U.toast("success", (data && data.message) || "完成");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
    },
    template: `
      <div class="ops-workspace page-misc" v-loading="loading">
        <div class="ops-hint" :class="{ warn: !hasChar(current) }">{{ targetText }}</div>
        <div class="misc-board">
          <section class="misc-card misc-card-pvp">
            <div class="misc-card-head">
              <div>
                <h3>PVP 竞技场设置</h3>
                <p>修改当前角色决斗场段位、胜场与点数</p>
              </div>
              <button class="btn primary" type="button" @click="savePvp">保存 PVP</button>
            </div>
            <div class="misc-pvp-grid">
              <label class="misc-field">
                <span>决斗段位</span>
                <select v-model.number="pvp.grade">
                  <option v-for="(name, index) in ranks" :key="name" :value="index">{{ name }}</option>
                </select>
              </label>
              <label class="misc-field">
                <span>胜场数</span>
                <input type="number" v-model.number="pvp.win">
              </label>
              <label class="misc-field">
                <span>胜点</span>
                <input type="number" v-model.number="pvp.win_point">
              </label>
              <label class="misc-field">
                <span>PVP 点数</span>
                <input type="number" v-model.number="pvp.pvp_point">
              </label>
            </div>
          </section>

          <section class="misc-card">
            <div class="misc-card-head">
              <div>
                <h3>账号级解锁</h3>
                <p>作用于当前选中的整个游戏账号</p>
              </div>
            </div>
            <div class="misc-action-grid">
              <button class="misc-action-btn" type="button" @click="run('misc_unlock_account_limit', false, '解除当前账号限制？')">
                <span class="mab-title">解除账号限制</span>
                <span class="mab-desc">清除安全限制与登录封禁标记</span>
              </button>
              <button class="misc-action-btn" type="button" @click="run('misc_unlock_dungeon', false, '为当前账号开启全图全难度？')">
                <span class="mab-title">全图全难度</span>
                <span class="mab-desc">解锁当前账号全部地下城与难度</span>
              </button>
            </div>
          </section>

          <section class="misc-card">
            <div class="misc-card-head">
              <div>
                <h3>角色快捷功能</h3>
                <p>直接修改当前选中的角色权限与每日次数</p>
              </div>
            </div>
            <div class="misc-action-grid">
              <button class="misc-action-btn" type="button" @click="run('misc_enable_lr_slot', true, '为当前角色开启左右槽？')">
                <span class="mab-title">开启左右槽</span>
                <span class="mab-desc">直接开启辅助装备与魔法石槽位</span>
              </button>
              <button class="misc-action-btn" type="button" @click="run('misc_unlock_equip_level', true, '取消当前角色装备等级限制？')">
                <span class="mab-title">无视装备等级</span>
                <span class="mab-desc">解除低等级角色的装备穿戴限制</span>
              </button>
              <button class="misc-action-btn" type="button" @click="run('misc_max_expert', true, '设置副职业满级？')">
                <span class="mab-title">副职业满级</span>
                <span class="mab-desc">一键将当前角色副职业升至满级</span>
              </button>
              <button class="misc-action-btn" type="button" @click="run('misc_unlimited_weight', true, '取消负重限制？')">
                <span class="mab-title">无限负重</span>
                <span class="mab-desc">大幅提升或解除角色背包负重上限</span>
              </button>
              <button class="misc-action-btn" type="button" @click="run('misc_reset_altar', true, '重置祭坛次数？')">
                <span class="mab-title">重置祭坛次数</span>
                <span class="mab-desc">恢复今日极限/守护者祭坛挑战次数</span>
              </button>
              <button class="misc-action-btn" type="button" @click="run('misc_reset_dimension', true, '重置次元次数？')">
                <span class="mab-title">重置异次元次数</span>
                <span class="mab-desc">重置当前角色异界地下城入场计数</span>
              </button>
            </div>
          </section>
        </div>
      </div>
    `,
  };

  function todayISO() {
    const d = new Date();
    const m = String(d.getMonth() + 1).padStart(2, "0");
    const day = String(d.getDate()).padStart(2, "0");
    return d.getFullYear() + "-" + m + "-" + day;
  }

  function clone(obj) {
    return JSON.parse(JSON.stringify(obj || {}));
  }

  window.PageWelfare = {
    name: "page-welfare",
    props: ["info"],
    data() {
      return {
        tab: "groups",
        visitedTabs: { groups: true, schemes: false, logs: false },
        loading: false,
        running: false,
        busy: false,
        statusText: "",
        hint: "",
        groups: [],
        schemes: [],
        logs: [],
        schemeNames: [],
        selectedGroupId: "",
        selectedSchemeId: "",
        groupType: "all",
        logDay: todayISO(),
        logScheme: "",
        logKeyword: "",
        logLoading: false,
        logUpdatedAt: "",
        // 发放记录一次最多 2000 行：只把当前页交给表格
        logPage: 1,
        logPageSize: 100,
        // 记录页自动刷新：默认开。服务挂着自动发的时候，盯在这一页也能看到新记录。
        // 只在「发放记录」tab + 页面可见时才跑，切走就停，不白烧。
        autoRefreshLogs: true,
        startedAt: 0,
        elapsedText: "0小时00分00秒",
        countdownText: "0小时00分00秒",
        secondsToNext: -1,
        mailTypes: I.mailTypes,
        enhanceLevels: I.enhanceLevels,
        forgeLevels: I.forgeLevels,
        redTypes: I.redTypes,
        groupDlg: {
          visible: false,
          form: null,
          items: [],
          gold: 0,
          cera: 0,
          ceraPoint: 0,
          editMode: false,
          selected: [],
        },
        rewardDlg: {
          visible: false,
          form: null,
          index: -1,
          keyword: "",
          items: [],
          loading: false,
          multi: false,
          noAutoMail: false,
        },
        schemeDlg: { visible: false, form: null, source: null, timeDraft: "20:00" },
        previewDlg: { visible: false, note: "", online: [], chosen: [], title: "" },
      };
    },
    computed: {
      selectedGroup() {
        return this.groups.find((row) => row.id === this.selectedGroupId) || null;
      },
      selectedScheme() {
        return this.schemes.find((row) => row.id === this.selectedSchemeId) || null;
      },
      enabledGroups() {
        return this.groups.filter((row) => row.enabled);
      },
      filteredGroups() {
        const type = this.groupType;
        if (type === "all") return this.groups;
        return this.groups.filter((group) => {
          const used = group.used_by || [];
          const linked = this.schemes.filter((scheme) => used.indexOf(scheme.name) >= 0);
          if (type === "unused") return !used.length;
          if (type === "chosen") return linked.some((scheme) => scheme.sendChosen);
          if (type === "online") {
            if (!used.length) return true;
            return linked.some((scheme) => scheme.sendOnline);
          }
          return true;
        });
      },
      /** 只把当前这一页记录交给表格（2000 行 × 9 列全渲染太重）。 */
      pagedLogs() {
        const start = (this.logPage - 1) * this.logPageSize;
        return this.logs.slice(start, start + this.logPageSize);
      },
      logPageCount() {
        return Math.max(1, Math.ceil(this.logs.length / this.logPageSize) || 1);
      },
    },
    watch: {
      tab(tab) {
        this.watchTab(tab);
      },
      autoRefreshLogs() {
        this.syncLogPoll();
      },
    },
    mounted() {
      this._justMounted = true;
      this.reload();
      this.startPoll();
      document.addEventListener("visibilitychange", this.onLogVisibility);
      this.syncLogPoll();
    },
    activated() {
      if (this._justMounted) {
        this._justMounted = false;
      } else {
        this.reload();
      }
      this.startPoll();
      document.addEventListener("visibilitychange", this.onLogVisibility);
      this.syncLogPoll();
    },
    deactivated() {
      this.stopPoll();
      document.removeEventListener("visibilitychange", this.onLogVisibility);
      this.stopLogPoll();
    },
    beforeUnmount() {
      this.stopPoll();
      document.removeEventListener("visibilitychange", this.onLogVisibility);
      this.stopLogPoll();
    },
    methods: {
      applyStatus(data) {
        if (!data) return;
        if (data.running != null) {
          const was = this.running;
          this.running = !!data.running;
          if (this.running && !was) this.markStarted();
          if (!this.running && was) this.resetTimer();
        }
        if (data.busy != null) this.busy = !!data.busy;
        if (data.seconds_to_next != null) this.secondsToNext = Number(data.seconds_to_next);
        if (data.status) this.statusText = data.status;
        if (data.hint) this.hint = data.hint;
        this.syncTimer();
      },
      markStarted() {
        this.startedAt = Date.now();
        this.updateClocks();
      },
      resetTimer() {
        this.startedAt = 0;
        this.secondsToNext = -1;
        this.elapsedText = U.formatDuration(0);
        this.countdownText = U.formatDuration(0);
      },
      syncTimer() {
        if (this.running && !this.startedAt) this.startedAt = Date.now();
        if (!this.running) {
          U.stopTimer(this, "clock");
          return;
        }
        U.startTimer(this, "clock", this.updateClocks, 1000);
        this.updateClocks();
      },
      updateClocks() {
        // 时长文案走共用函数（分也补零 → 0小时00分00秒），本页不再自己写一份
        if (this.startedAt) {
          this.elapsedText = U.formatDuration((Date.now() - this.startedAt) / 1000);
        }
        if (this.secondsToNext >= 0) {
          this.countdownText = U.formatDuration(this.secondsToNext);
          this.secondsToNext = Math.max(0, this.secondsToNext - 1);
        } else {
          this.countdownText = U.formatDuration(0);
        }
      },
      startPoll() {
        U.startTimer(this, "status", this.pollStatus, 2000);
      },
      stopPoll() {
        U.stopTimer(this, "status");
        U.stopTimer(this, "clock");
        this.stopLogPoll();
      },
      async pollStatus() {
        try {
          this.applyStatus(await window.gmApi.call("welfare_status"));
        } catch (err) {
          /* 轮询失败不打断页面 */
        }
      },
      async reload() {
        this.loading = true;
        try {
          const tasks = [this.loadGroups(), this.loadSchemes()];
          if (this.tab === "logs") tasks.push(this.loadLogs());
          await Promise.all(tasks);
        } finally {
          this.loading = false;
        }
      },
      async loadGroups() {
        try {
          const data = await window.gmApi.call("welfare_list_templates");
          this.groups = (data && data.templates) || [];
          this.applyStatus(data);
          if (this.selectedGroupId && !this.groups.some((row) => row.id === this.selectedGroupId)) {
            this.selectedGroupId = "";
          }
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async loadSchemes() {
        try {
          const data = await window.gmApi.call("welfare_list_schemes");
          this.schemes = (data && data.schemes) || [];
          this.applyStatus(data);
          if (this.selectedSchemeId && !this.schemes.some((row) => row.id === this.selectedSchemeId)) {
            this.selectedSchemeId = "";
          }
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      setLogToday() {
        this.logDay = todayISO();
        this.loadLogs(true);
      },
      stopLogPoll() {
        U.stopTimer(this, "logs");
      },
      /** quiet=true 用于自动刷新：不弹 toast、不显示转圈，失败了静默等下一轮。 */
      async loadLogs(quiet) {
        if (this.logLoading) return;          // 上一轮还没回来就别叠
        const manual = !quiet;
        if (manual) this.logLoading = true;
        try {
          const data = await window.gmApi.call(
            "welfare_list_logs",
            this.logDay || "",
            this.logScheme || "",
            this.logKeyword || "",
            2000
          );
          this.logs = (data && data.logs) || [];
          this.schemeNames = (data && data.scheme_names) || [];
          this.logUpdatedAt = U.nowStamp();
          // 记录变少（清理/换筛选）时把页码收回范围内，避免停在空页
          if (this.logPage > this.logPageCount) this.logPage = this.logPageCount;
          this.applyStatus(data);
        } catch (err) {
          if (manual) U.toast("error", U.errText(err));
        } finally {
          if (manual) this.logLoading = false;
        }
      },
      /** 记录页轮询：只有停在「发放记录」tab、页面可见、且没关自动刷新时才跑。 */
      syncLogPoll() {
        const want = this.tab === "logs" && this.autoRefreshLogs && !document.hidden;
        if (want) {
          U.startTimer(this, "logs", () => this.loadLogs(true), 3000);
        } else {
          U.stopTimer(this, "logs");
        }
      },
      onLogVisibility() {
        this.syncLogPoll();
        if (this.tab === "logs" && this.autoRefreshLogs && !document.hidden) this.loadLogs(true);
      },
      watchTab(tab) {
        if (tab) this.visitedTabs[tab] = true;
        this.syncLogPoll();
        if (tab === "logs") this.loadLogs(true);
      },
      async toggleService() {
        if (this.running) {
          try {
            this.applyStatus(await window.gmApi.call("welfare_stop"));
            U.toast("success", "福利服务已停止");
          } catch (err) {
            U.toast("error", U.errText(err));
          }
          return;
        }
        if (!U.requireDb(this.info)) return;
        if (!this.schemes.length) {
          U.toast("warning", "还没有任何发放方案，先到「发放方案」里添加一个");
          this.tab = "schemes";
          return;
        }
        if (!this.enabledGroups.length) {
          U.toast("warning", "还没有启用任何物品组，到「物品组」把要发的组点「启用」才会发");
        }
        try {
          this.applyStatus(await window.gmApi.call("welfare_start"));
          U.toast("success", "福利服务已启动，切走页面也会继续跑");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async setGroupEnabled(row, enabled) {
        if (!row || !row.id) return;
        if (!!row.enabled === !!enabled) return;
        try {
          await window.gmApi.call("welfare_toggle_template", row.id);
          await this.loadGroups();
          await this.loadSchemes();
          U.toast("success", "「" + (row.name || "物品组") + "」已" + (enabled ? "启用" : "停用"));
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async toggleScheme(row) {
        try {
          await window.gmApi.call("welfare_toggle_scheme", row.id);
          await this.loadSchemes();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      isItemReward(row) {
        return Number((row && row.itemID) || 0) > 0;
      },
      splitGroup(form) {
        const rewards = (form && form.rewards) || [];
        const items = [];
        let gold = 0;
        let cera = 0;
        let ceraPoint = 0;
        rewards.forEach((raw) => {
          const row = clone(raw);
          if (this.isItemReward(row)) {
            cera += Number(row.cera || 0);
            ceraPoint += Number(row.ceraPoint || 0);
            row.cera = 0;
            row.ceraPoint = 0;
            items.push(row);
          } else {
            gold += Number(row.gold || 0);
            cera += Number(row.cera || 0);
            ceraPoint += Number(row.ceraPoint || 0);
          }
        });
        if (!cera) cera = Number((form && form.cera) || 0);
        if (!ceraPoint) ceraPoint = Number((form && form.ceraPoint) || 0);
        if (!gold) {
          const itemGold = items.reduce((sum, row) => sum + Number(row.gold || 0), 0);
          gold = Math.max(0, Number((form && form.gold) || 0) - itemGold);
        }
        return { items, gold, cera, ceraPoint };
      },
      mergeGroup(dlg) {
        const items = ((dlg && dlg.items) || []).map((row) => {
          const next = clone(row);
          next.cera = 0;
          next.ceraPoint = 0;
          return next;
        });
        const gold = Number((dlg && dlg.gold) || 0);
        const cera = Number((dlg && dlg.cera) || 0);
        const ceraPoint = Number((dlg && dlg.ceraPoint) || 0);
        if (gold || cera || ceraPoint) {
          items.push({
            itemID: 0,
            itemName: "",
            num: 0,
            gold,
            cera,
            ceraPoint,
            mailType: "普通邮件",
            enhanceValue: 0,
            forgeLevel: 0,
            increaseType: 0,
            increaseValue: 0,
            seal: 0,
            topGrade: 0,
            endurance: 0,
          });
        }
        return items;
      },
      blankRewardRow() {
        return {
          itemID: 0,
          itemName: "",
          num: 1,
          gold: 0,
          cera: 0,
          ceraPoint: 0,
          mailType: "普通邮件",
          enhanceValue: 0,
          forgeLevel: 0,
          increaseType: 0,
          increaseValue: 0,
          seal: 0,
          topGrade: 0,
          endurance: 0,
        };
      },
      redLabel(row) {
        const type = Number((row && row.increaseType) || 0);
        if (!type) return "无红字";
        const found = this.redTypes.find((item) => Number(item.value) === type);
        return (found && found.label) || "无红字";
      },
      todaySent(row) {
        return Number((row && row.today_done) || 0) > 0;
      },
      async openGroup(row) {
        try {
          const data = row
            ? { template: clone(row) }
            : await window.gmApi.call("welfare_blank_template");
          const form = clone((data && data.template) || row || {});
          if (!form.rewards) form.rewards = [];
          if (!form.sender) form.sender = "很大丶1184582324";
          if (!form.message) form.message = "";
          const split = this.splitGroup(form);
          this.groupDlg = {
            visible: true,
            form,
            items: split.items,
            gold: split.gold,
            cera: split.cera,
            ceraPoint: split.ceraPoint,
            editMode: false,
            selected: [],
          };
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      closeGroup() {
        this.groupDlg.visible = false;
      },
      async saveGroup() {
        const form = this.groupDlg.form;
        if (!form || !String(form.name || "").trim()) {
          U.toast("warning", "请填写物品组名称");
          return;
        }
        form.rewards = this.mergeGroup(this.groupDlg);
        try {
          const data = await window.gmApi.call("welfare_save_template", form);
          this.selectedGroupId = data && data.template ? data.template.id : form.id;
          this.groupDlg.visible = false;
          await this.loadGroups();
          await this.loadSchemes();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async copyGroup() {
        if (!this.selectedGroup) {
          U.toast("warning", "请先选择要复制的物品组");
          return;
        }
        try {
          const data = await window.gmApi.call(
            "welfare_copy_template",
            this.selectedGroup.id,
            this.selectedGroup.name + "-副本"
          );
          this.selectedGroupId = data && data.template ? data.template.id : "";
          await this.loadGroups();
          await this.loadSchemes();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async removeGroup() {
        if (!this.selectedGroup) {
          U.toast("warning", "请先选择要删除的物品组");
          return;
        }
        const used = this.selectedGroup.used_by || [];
        const extra = used.length ? "\n方案「" + used.join("、") + "」正在用这个组，删了那些方案就没东西可发。" : "";
        const ok = await U.confirm("确定删除物品组「" + this.selectedGroup.name + "」？" + extra, "删除物品组");
        if (!ok) return;
        try {
          await window.gmApi.call("welfare_delete_template", this.selectedGroup.id);
          this.selectedGroupId = "";
          await this.loadGroups();
          await this.loadSchemes();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      guessMailType(info) {
        const text = String((info && (info.type_zh || info.typeZh || info.name)) || "");
        if (text.indexOf("时装") >= 0 || text.indexOf("avatar") >= 0) return "时装邮件";
        if (text.indexOf("宠物") >= 0 || text.indexOf("creature") >= 0) return "宠物邮件";
        return "";
      },
      applyMailGuess(info) {
        if (this.rewardDlg.noAutoMail) return;
        const guessed = this.guessMailType(info);
        if (guessed) this.onMailTypeChange(guessed);
      },
      onMailTypeChange(value) {
        const form = this.rewardDlg.form;
        if (!form) return;
        if (value) form.mailType = value;
        if (form.mailType === "时装邮件") {
          if (Number(form.num || 0) <= 1) form.num = 773;
          if (Number(form.endurance || 0) < 1) form.endurance = 1;
        }
      },
      async openReward(row, index) {
        let form;
        if (row) {
          form = clone(row);
        } else {
          try {
            const data = await window.gmApi.call("welfare_blank_reward");
            form = clone((data && data.reward) || this.blankRewardRow());
          } catch (err) {
            form = this.blankRewardRow();
          }
        }
        this.rewardDlg = {
          visible: true,
          form,
          index: index == null ? -1 : index,
          keyword: "",
          items: [],
          loading: false,
          multi: this.rewardDlg.multi,
          noAutoMail: this.rewardDlg.noAutoMail,
        };
        this.searchRewardItems();
      },
      closeReward() {
        this.rewardDlg.visible = false;
      },
      async searchRewardItems() {
        this.rewardDlg.loading = true;
        try {
          const data = await window.gmApi.call("search_items", this.rewardDlg.keyword || "", 200);
          this.rewardDlg.items = (data && data.items) || [];
        } catch (err) {
          this.rewardDlg.items = [];
        } finally {
          this.rewardDlg.loading = false;
        }
      },
      pickRewardItem(row) {
        if (!row || !this.rewardDlg.form) return;
        if (this.rewardDlg.multi) {
          this.pushItemRow({
            itemID: row.id,
            itemName: row.name || "",
            num: 1,
            gold: 0,
            mailType: this.guessMailType(row) || "普通邮件",
          });
          U.toast("success", "已添加 " + (row.name || row.id));
          return;
        }
        this.rewardDlg.form.itemID = row.id;
        this.rewardDlg.form.itemName = row.name || "";
        this.applyMailGuess(row);
      },
      async lookupRewardItem() {
        const id = Number(this.rewardDlg.form.itemID || 0);
        if (id <= 0) {
          this.rewardDlg.form.itemName = "";
          return;
        }
        try {
          const data = await window.gmApi.call("get_item_info", id);
          this.rewardDlg.form.itemName = (data && (data.name || data.item_name)) || ("[" + id + "]");
          this.applyMailGuess(data);
        } catch (err) {
          this.rewardDlg.form.itemName = "[" + id + "]";
        }
      },
      pushItemRow(raw) {
        const row = Object.assign(this.blankRewardRow(), clone(raw) || {});
        row.itemID = Number(row.itemID || 0);
        row.num = Number(row.num || 1);
        row.gold = Number(row.gold || 0);
        row.cera = 0;
        row.ceraPoint = 0;
        row.increaseType = Number(row.increaseType || 0);
        row.seal = row.seal ? 1 : 0;
        row.topGrade = row.topGrade ? 1 : 0;
        if (!row.id) row.id = "tmp" + Date.now() + Math.floor(Math.random() * 1000);
        if (this.rewardDlg.index >= 0) {
          this.groupDlg.items.splice(this.rewardDlg.index, 1, row);
          this.rewardDlg.index = -1;
        } else {
          this.groupDlg.items.push(row);
        }
        return row;
      },
      confirmReward() {
        const form = this.rewardDlg.form || {};
        const itemID = Number(form.itemID || 0);
        const gold = Number(form.gold || 0);
        if (itemID <= 0 && gold <= 0) {
          U.toast("warning", "请填写道具代码或金币");
          return;
        }
        const editing = this.rewardDlg.index >= 0;
        this.pushItemRow(form);
        if (editing) {
          this.rewardDlg.visible = false;
          return;
        }
        this.rewardDlg.form = this.blankRewardRow();
        U.toast("success", "已添加到道具列表");
      },
      onGroupItemSelect(rows) {
        this.groupDlg.selected = rows || [];
      },
      async removeSelectedItems() {
        const selected = this.groupDlg.selected || [];
        if (!selected.length) {
          U.toast("warning", "请先勾选要删除的道具");
          return;
        }
        const ok = await U.confirm("删除选中的 " + selected.length + " 条道具？", "删除道具");
        if (!ok) return;
        const ids = {};
        selected.forEach((row) => {
          ids[row.id] = true;
        });
        this.groupDlg.items = this.groupDlg.items.filter((row) => !ids[row.id]);
        this.groupDlg.selected = [];
      },
      async openScheme(row) {
        try {
          const data = row
            ? { scheme: clone(row) }
            : await window.gmApi.call("welfare_blank_scheme");
          const form = clone((data && data.scheme) || row || {});
          if (!form.times) form.times = ["20:00:00"];
          this.schemeDlg = { visible: true, form, source: clone(form), timeDraft: "20:00" };
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      closeScheme() {
        this.schemeDlg.visible = false;
      },
      addTime() {
        const parsed = String(this.schemeDlg.timeDraft || "").trim();
        if (!parsed) return;
        const times = this.schemeDlg.form.times || [];
        let text = parsed;
        if (/^\d{1,2}:\d{2}$/.test(parsed)) text = parsed.length === 4 ? "0" + parsed + ":00" : parsed + ":00";
        else if (/^\d{1,2}:\d{2}:\d{2}$/.test(parsed)) text = parsed;
        if (times.indexOf(text) < 0) times.push(text);
        times.sort();
        this.schemeDlg.form.times = times;
      },
      removeTime(slot) {
        this.schemeDlg.form.times = (this.schemeDlg.form.times || []).filter((item) => item !== slot);
      },
      async saveScheme() {
        const form = this.schemeDlg.form;
        if (!form || !String(form.name || "").trim()) {
          U.toast("warning", "请填写方案名称");
          return;
        }
        if (!form.sendOnline && !form.sendChosen) {
          U.toast("warning", "请至少勾选「发放在线玩家」或「发放天选之人」");
          return;
        }
        try {
          const payload = Object.assign({}, this.schemeDlg.source || {}, form);
          const data = await window.gmApi.call("welfare_save_scheme", payload);
          this.selectedSchemeId = data && data.scheme ? data.scheme.id : form.id;
          this.schemeDlg.visible = false;
          await this.loadSchemes();
          await this.loadGroups();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async removeScheme() {
        if (!this.selectedScheme) {
          U.toast("warning", "请先选择要删除的方案");
          return;
        }
        const ok = await U.confirm("确定删除发放方案「" + this.selectedScheme.name + "」？", "删除方案");
        if (!ok) return;
        try {
          await window.gmApi.call("welfare_delete_scheme", this.selectedScheme.id);
          this.selectedSchemeId = "";
          await this.loadSchemes();
          await this.loadGroups();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async patchScheme(row, field, value) {
        if (!row) return;
        if (field === "sendOnline" || field === "sendChosen") {
          const nextOnline = field === "sendOnline" ? value : row.sendOnline;
          const nextChosen = field === "sendChosen" ? value : row.sendChosen;
          if (!nextOnline && !nextChosen) {
            U.toast("warning", "请至少勾选「发放在线」或「发放天选」");
            return;
          }
        }
        const payload = clone(row);
        payload[field] = value;
        try {
          await window.gmApi.call("welfare_save_scheme", payload);
          await this.loadSchemes();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async onTodayClick(row) {
        if (!this.todaySent(row)) {
          U.toast("warning", "这个方案今天还没有发放记录");
          return;
        }
        this.selectedSchemeId = row.id;
        await this.resetToday();
      },
      async previewScheme() {
        if (!this.selectedScheme) {
          U.toast("warning", "请先选择一个方案");
          return;
        }
        if (!U.requireDb(this.info)) return;
        try {
          const data = await window.gmApi.call("welfare_preview", this.selectedScheme.id);
          this.previewDlg = {
            visible: true,
            title: "试算预览 · " + this.selectedScheme.name,
            note: (data && data.note) || "",
            online: (data && data.online) || [],
            chosen: (data && data.chosen) || [],
          };
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async dispatchNow() {
        if (!this.selectedScheme) {
          U.toast("warning", "请先选择一个方案");
          return;
        }
        if (!U.requireDb(this.info)) return;
        const ok = await U.confirm(
          "立即发放方案「" + this.selectedScheme.name + "」？只发给当前在线、符合条件的玩家，不计入循环次数。",
          "立即发放"
        );
        if (!ok) return;
        try {
          const data = await window.gmApi.call("welfare_dispatch_now", this.selectedScheme.id);
          U.toast("success", (data && data.message) || "已开始发放");
          this.applyStatus(data);
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async resetToday() {
        if (!this.selectedScheme) {
          U.toast("warning", "请先选择一个方案");
          return;
        }
        const ok = await U.confirm(
          "重置方案「" + this.selectedScheme.name + "」今天的发放标记？时间点还没过的话到点会再发一次。",
          "重置今日记录"
        );
        if (!ok) return;
        try {
          await window.gmApi.call("welfare_reset_today", this.selectedScheme.id);
          await this.loadSchemes();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      logRowClass({ row }) {
        if (!row) return "";
        if (row.result === "成功") return "row-online";
        if (row.result === "失败") return "row-deleted";
        return "";
      },
      async exportLogs() {
        try {
          const data = await window.gmApi.call("welfare_export_logs", this.logDay || "", this.logScheme || "", this.logKeyword || "");
          if (data && data.cancelled) return;
          U.toast("success", (data && data.message) || "已导出");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async clearLogs(days) {
        const msg = days ? "清理 30 天前的发放记录？" : "清空全部发放记录？此操作不可恢复。";
        const ok = await U.confirm(msg, "清理记录");
        if (!ok) return;
        try {
          await window.gmApi.call("welfare_clear_logs", days || 0);
          await this.loadLogs();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
    },
    template: `
      <div class="ops-workspace wf-workspace" v-loading="loading">
        <div class="inner-tabs">
          <button class="inner-tab" :class="{ active: tab === 'groups' }" type="button" @click="tab = 'groups'">物品组</button>
          <button class="inner-tab" :class="{ active: tab === 'schemes' }" type="button" @click="tab = 'schemes'">发放方案</button>
          <button class="inner-tab" :class="{ active: tab === 'logs' }" type="button" @click="tab = 'logs'">发放记录</button>
        </div>

        <div class="ops-bar" v-show="tab === 'groups'">
          <span class="search-label">福利类型</span>
          <select v-model="groupType">
            <option value="all">全部</option>
            <option value="online">在线福利</option>
            <option value="chosen">天选之人</option>
            <option value="unused">未使用</option>
          </select>
          <button class="btn primary" type="button" @click="openGroup(null)">添加物品组</button>
          <button class="btn" type="button" :disabled="!selectedGroup" @click="copyGroup">复制</button>
          <button class="btn danger" type="button" :disabled="!selectedGroup" @click="removeGroup">删除</button>
          <button class="btn enable" type="button" :disabled="!selectedGroup || !!selectedGroup.enabled" @click="setGroupEnabled(selectedGroup, true)">启用</button>
          <button class="btn" type="button" :disabled="!selectedGroup || !selectedGroup.enabled" @click="setGroupEnabled(selectedGroup, false)">停用</button>
          <span class="spacer"></span>
          <span class="wf-state" :class="{ on: running, busy }">{{ running ? (busy ? '正在发放' : '运行中') : '未启动' }}</span>
        </div>
        <div class="ops-table" v-show="tab === 'groups'">
          <gm-table :data="filteredGroups" height="100%" highlight-current-row empty-text="还没有物品组，点「添加物品组」建一个" @row-click="(row) => selectedGroupId = row.id" @row-dblclick="openGroup">
            <gm-col label="状态" width="70" align="center">
              <template #default="{ row }">
                <span class="wf-pill-tag" :class="row.enabled ? 'on' : 'off'">
                  {{ row.enabled ? '启用' : '停用' }}
                </span>
              </template>
            </gm-col>
            <gm-col prop="name" label="物品组名称" min-width="180" show-overflow-tooltip />
            <gm-col label="道具数量" width="150">
              <template #default="{ row }">{{ row.item_count || 0 }} (双击:查看/修改)</template>
            </gm-col>
            <gm-col prop="gold" label="金币" width="90" />
            <gm-col prop="cera" label="点券" width="100" />
            <gm-col prop="ceraPoint" label="代币券" width="100" />
            <gm-col label="是否启用" width="90" align="center">
              <template #default="{ row }"><input type="checkbox" :checked="row.enabled" @click.stop="setGroupEnabled(row, !row.enabled)"></template>
            </gm-col>
            <gm-col prop="created" label="添加时间" min-width="150" show-overflow-tooltip />
            <gm-col prop="updated" label="修改时间" min-width="150" show-overflow-tooltip />
          </gm-table>
        </div>
        <div class="wf-foot" v-show="tab === 'groups'">行数: {{ filteredGroups.length }}</div>

        <div class="ops-bar" v-show="tab === 'schemes'">
          <button class="btn primary" type="button" @click="openScheme(null)">添加发放方案</button>
          <button class="btn" type="button" :disabled="!selectedScheme" @click="openScheme(selectedScheme)">编辑</button>
          <button class="btn" type="button" :disabled="!selectedScheme" @click="previewScheme">试算预览</button>
          <button class="btn" type="button" :disabled="!selectedScheme" @click="dispatchNow">立即发放</button>
          <button class="btn danger" type="button" :disabled="!selectedScheme" @click="removeScheme">删除</button>
          <span class="spacer"></span>
          <span class="wf-state" :class="{ on: running, busy }">{{ running ? (busy ? '正在发放' : '运行中') : '未启动' }}</span>
        </div>
        <div class="wf-scheme-body" v-if="visitedTabs.schemes" v-show="tab === 'schemes'">
          <div class="ops-table">
            <gm-table :data="schemes" height="100%" highlight-current-row empty-text="还没有发放方案" @row-click="(row) => selectedSchemeId = row.id" @row-dblclick="openScheme">
              <gm-col label="" width="44" align="center">
                <template #default="{ row }"><input type="checkbox" :checked="row.enabled" @click.stop="toggleScheme(row)"></template>
              </gm-col>
              <gm-col prop="name" label="发放方案" width="120" show-overflow-tooltip />
              <gm-col prop="schedule_text" label="发放时间" width="140" show-overflow-tooltip />
              <gm-col label="今日是否已发放" width="120" align="center">
                <template #default="{ row }"><input type="checkbox" :checked="todaySent(row)" @click.stop.prevent="onTodayClick(row)"></template>
              </gm-col>
              <gm-col label="是否每天重复" width="110" align="center">
                <template #default="{ row }"><input type="checkbox" :checked="row.repeatDaily" @click.stop="patchScheme(row, 'repeatDaily', !row.repeatDaily)"></template>
              </gm-col>
              <gm-col label="是否发放在线" width="110" align="center">
                <template #default="{ row }"><input type="checkbox" :checked="row.sendOnline" @click.stop="patchScheme(row, 'sendOnline', !row.sendOnline)"></template>
              </gm-col>
              <gm-col label="是否发放天选" width="110" align="center">
                <template #default="{ row }"><input type="checkbox" :checked="row.sendChosen" @click.stop="patchScheme(row, 'sendChosen', !row.sendChosen)"></template>
              </gm-col>
              <gm-col label="过滤假人" width="90" align="center">
                <template #default="{ row }"><input type="checkbox" :checked="row.filterBot" @click.stop="patchScheme(row, 'filterBot', !row.filterBot)"></template>
              </gm-col>
            </gm-table>
          </div>
          <aside class="wf-launch">
            <div class="wf-launch-meta">
              <div class="wf-launch-title" :class="{ on: running, busy }">{{ running ? (busy ? '自动发放福利正在发放中，请不要退出程序' : '自动发放福利已启动请不要退出程序到达发放时间会自动发放') : '自动发放福利未启动' }}</div>
              <div class="wf-clock-row">
                <div class="wf-clock">
                  <span class="wf-clock-label">已用时</span>
                  <span class="wf-clock-value" :class="{ on: running }">{{ elapsedText }}</span>
                </div>
                <div class="wf-clock">
                  <span class="wf-clock-label">距离下次发放</span>
                  <span class="wf-clock-value next" :class="{ on: running && secondsToNext >= 0 }">{{ countdownText }}</span>
                </div>
              </div>
            </div>
            <button class="wf-launch-btn" :class="{ running, busy }" type="button" :title="running ? '停止福利服务' : '启动后才会按方案自动发'" @click="toggleService">
              <span class="wf-launch-icon" aria-hidden="true">
                <svg v-if="!running" viewBox="0 0 24 24"><path d="M8 5.8v12.4L19 12z"/></svg>
                <svg v-else viewBox="0 0 24 24"><rect x="6" y="6" width="12" height="12" rx="1"/></svg>
              </span>
              <span class="wf-launch-label">{{ running ? '停止' : '启动' }}</span>
            </button>
          </aside>
        </div>

        <div class="ops-bar" v-show="tab === 'logs'">
          <span class="search-label">日期</span>
          <input type="date" v-model="logDay">
          <button class="btn" type="button" @click="logDay = ''; loadLogs(true)">全部</button>
          <button class="btn" type="button" @click="setLogToday">今天</button>
          <select v-model="logScheme" @change="loadLogs(true)">
            <option value="">全部方案</option>
            <option v-for="name in schemeNames" :key="name" :value="name">{{ name }}</option>
          </select>
          <input type="text" v-model="logKeyword" placeholder="角色 / 账号 / 奖励" @keydown.enter="loadLogs(true)">
          <button class="btn" type="button" :disabled="logLoading" @click="loadLogs(true)">
            <span class="wf-spin" v-if="logLoading" aria-hidden="true"></span>刷新
          </button>
          <label class="check"><input type="checkbox" v-model="autoRefreshLogs"> 自动刷新</label>
          <span class="hint" v-if="autoRefreshLogs">每 3 秒</span>
          <span class="spacer"></span>
          <span class="hint" v-if="logUpdatedAt">更新于 {{ logUpdatedAt }}</span>
          <button class="btn" type="button" @click="exportLogs">导出CSV</button>
          <button class="btn" type="button" @click="clearLogs(30)">清理30天前</button>
          <button class="btn danger" type="button" @click="clearLogs(0)">清空全部</button>
        </div>
        <div class="ops-table" v-if="visitedTabs.logs" v-show="tab === 'logs'">
          <gm-table :data="pagedLogs" height="100%" :row-class-name="logRowClass" empty-text="还没有发放记录">
            <gm-col prop="run_time" label="时间" width="140" />
            <gm-col prop="scheme_name" label="方案" width="110" show-overflow-tooltip />
            <gm-col prop="kind" label="类型" width="80" />
            <gm-col prop="char_name" label="角色" width="110" show-overflow-tooltip />
            <gm-col prop="account_name" label="账号" width="110" show-overflow-tooltip />
            <gm-col prop="lev" label="等级" width="50" />
            <gm-col prop="reward" label="奖励" min-width="180" show-overflow-tooltip />
            <gm-col prop="result" label="结果" width="70" />
            <gm-col prop="note" label="备注" min-width="120" show-overflow-tooltip />
          </gm-table>
        </div>
        <div class="wf-foot" v-show="tab === 'logs'">
          <!-- 一次最多 2000 行，只渲染当前页；行数少时不显示翻页 -->
          <template v-if="logs.length > logPageSize">
            <button class="btn mini-btn" type="button" :disabled="logPage <= 1" @click="logPage = 1">首页</button>
            <button class="btn mini-btn" type="button" :disabled="logPage <= 1" @click="logPage -= 1">上一页</button>
          </template>
          <span>行数: {{ logs.length }}<template v-if="logs.length > logPageSize"> · 第 {{ logPage }}/{{ logPageCount }} 页</template></span>
          <template v-if="logs.length > logPageSize">
            <button class="btn mini-btn" type="button" :disabled="logPage >= logPageCount" @click="logPage += 1">下一页</button>
            <button class="btn mini-btn" type="button" :disabled="logPage >= logPageCount" @click="logPage = logPageCount">末页</button>
          </template>
        </div>

        <div class="dlg-mask" v-if="groupDlg.visible" @click.self="closeGroup">
          <div class="dlg wf xl wf-pack" @click.stop>
            <h3>{{ groupDlg.form && groupDlg.form.id ? '修改物品组' : '添加物品组' }}</h3>
            <div class="wf-pack-body" v-if="groupDlg.form">
              <aside class="wf-info">
                <div class="pane-head">信息</div>
                <label class="wf-info-row"><span>物品组名称</span><input type="text" v-model="groupDlg.form.name" placeholder="例如 9点福利包"></label>
                <label class="wf-info-row"><span>点券数量</span><input type="number" min="0" v-model.number="groupDlg.cera"></label>
                <label class="wf-info-row"><span>代币数量</span><input type="number" min="0" v-model.number="groupDlg.ceraPoint"></label>
                <label class="wf-info-row"><span>金币数量</span><input type="number" min="0" v-model.number="groupDlg.gold"></label>
                <label class="wf-info-row"><span>发件人</span><input type="text" v-model="groupDlg.form.sender"></label>
                <label class="wf-info-row"><span>书信</span><input type="text" v-model="groupDlg.form.message"></label>
                <label class="wf-info-row">
                  <span>发放</span>
                  <select v-model="groupDlg.form.drawMode">
                    <option value="all">全部发放</option>
                    <option value="random">随机抽取</option>
                  </select>
                </label>
                <label class="wf-info-row" v-if="groupDlg.form.drawMode === 'random'"><span>抽 N 条</span><input type="number" min="1" v-model.number="groupDlg.form.drawCount"></label>
                <label class="check"><input type="checkbox" v-model="groupDlg.form.enabled"> 启用物品组</label>
              </aside>
              <section class="wf-items">
                <div class="pane-head">道具列表</div>
                <div class="ops-bar">
                  <button class="btn primary" type="button" @click="openReward(null, -1)">添加道具</button>
                  <label class="check"><input type="checkbox" v-model="groupDlg.editMode"> 进入编辑模式</label>
                  <button class="btn danger" type="button" :disabled="!groupDlg.editMode" @click="removeSelectedItems">删除选中道具</button>
                </div>
                <div class="ops-table wf-embed">
                  <gm-table :data="groupDlg.items" height="100%" empty-text="还没有道具，点添加" :row-class-name="itemRowClass" @selection-change="onGroupItemSelect" @row-dblclick="(row, _col, event) => openReward(row, groupDlg.items.indexOf(row))">
                    <gm-col v-if="groupDlg.editMode" type="selection" width="36" />
                    <gm-col v-else label="序号" type="index" width="56" align="center" />
                    <gm-col v-if="groupDlg.editMode" label="序号" type="index" width="56" align="center" />
                    <gm-col label="邮件类型" width="88">
                      <template #default="{ row }">
                        <select v-if="groupDlg.editMode" v-model="row.mailType">
                          <option v-for="t in mailTypes" :key="'mt'+t" :value="t">{{ t }}</option>
                        </select>
                        <span v-else>{{ row.mailType }}</span>
                      </template>
                    </gm-col>
                    <gm-col label="道具名称" min-width="110" show-overflow-tooltip>
                      <template #default="{ row }">
                        <span class="item-cell">
                          <item-icon :id="row.itemID" :size="22" />
                          <input v-if="groupDlg.editMode" type="text" v-model="row.itemName">
                          <item-name v-else :id="row.itemID" :name="row.itemName" />
                        </span>
                      </template>
                    </gm-col>
                    <gm-col label="道具代码" width="80">
                      <template #default="{ row }">
                        <input v-if="groupDlg.editMode" type="number" v-model.number="row.itemID">
                        <span v-else>{{ row.itemID }}</span>
                      </template>
                    </gm-col>
                    <gm-col label="数量" width="58">
                      <template #default="{ row }">
                        <input v-if="groupDlg.editMode" type="number" min="0" v-model.number="row.num">
                        <span v-else>{{ row.num }}</span>
                      </template>
                    </gm-col>
                    <gm-col label="金币" width="58">
                      <template #default="{ row }">
                        <input v-if="groupDlg.editMode" type="number" min="0" v-model.number="row.gold">
                        <span v-else>{{ row.gold }}</span>
                      </template>
                    </gm-col>
                    <gm-col label="耐久" width="58">
                      <template #default="{ row }">
                        <input v-if="groupDlg.editMode" type="number" min="0" v-model.number="row.endurance">
                        <span v-else>{{ row.endurance }}</span>
                      </template>
                    </gm-col>
                    <gm-col label="强化" width="58">
                      <template #default="{ row }">
                        <select v-if="groupDlg.editMode" v-model.number="row.enhanceValue">
                          <option v-for="n in enhanceLevels" :key="'ie'+n" :value="Number(n)">{{ n }}</option>
                        </select>
                        <span v-else>{{ row.enhanceValue }}</span>
                      </template>
                    </gm-col>
                    <gm-col label="红字类型" width="88">
                      <template #default="{ row }">
                        <select v-if="groupDlg.editMode" v-model.number="row.increaseType">
                          <option v-for="r in redTypes" :key="'ir'+r.value" :value="Number(r.value)">{{ Number(r.value) ? r.label : '无红字' }}</option>
                        </select>
                        <span v-else>{{ redLabel(row) }}</span>
                      </template>
                    </gm-col>
                    <gm-col label="数值" width="58">
                      <template #default="{ row }">
                        <input v-if="groupDlg.editMode" type="number" min="0" v-model.number="row.increaseValue">
                        <span v-else>{{ row.increaseValue }}</span>
                      </template>
                    </gm-col>
                    <gm-col label="封装" width="44" align="center">
                      <template #default="{ row }"><input type="checkbox" :disabled="!groupDlg.editMode" :checked="!!row.seal" @change="row.seal = $event.target.checked ? 1 : 0"></template>
                    </gm-col>
                    <gm-col label="锻造" width="58">
                      <template #default="{ row }">
                        <select v-if="groupDlg.editMode" v-model.number="row.forgeLevel">
                          <option v-for="n in forgeLevels" :key="'if'+n" :value="Number(n)">{{ n }}</option>
                        </select>
                        <span v-else>{{ row.forgeLevel }}</span>
                      </template>
                    </gm-col>
                    <gm-col label="最上级" width="56" align="center">
                      <template #default="{ row }"><input type="checkbox" :disabled="!groupDlg.editMode" :checked="!!row.topGrade" @change="row.topGrade = $event.target.checked ? 1 : 0"></template>
                    </gm-col>
                  </gm-table>
                </div>
                <div class="wf-foot">道具数量: {{ groupDlg.items.length || '---' }}</div>
              </section>
            </div>
            <div class="dlg-actions">
              <button class="btn primary" type="button" @click="saveGroup">保存</button>
              <button class="btn" type="button" @click="closeGroup">取消</button>
            </div>
          </div>
        </div>

        <div class="dlg-mask" v-if="rewardDlg.visible" @click.self="closeReward">
          <div class="dlg wf xl wf-mail" @click.stop>
            <h3>{{ rewardDlg.index >= 0 ? '修改邮件' : '添加邮件' }}</h3>
            <div class="wf-mail-body" v-if="rewardDlg.form">
              <aside class="wf-mail-form">
                <div class="pane-head">邮件数据</div>
                <select v-model="rewardDlg.form.mailType" @change="onMailTypeChange()">
                  <option v-for="t in mailTypes" :key="'rm'+t" :value="t">{{ t }}</option>
                </select>
                <label class="wf-info-row"><span>代码</span><input type="number" v-model.number="rewardDlg.form.itemID" @blur="lookupRewardItem"></label>
                <div class="item-name item-name-row"><item-icon :id="rewardDlg.form.itemID" :size="22" /><item-name :id="rewardDlg.form.itemID" :name="rewardDlg.form.itemName" placeholder=" " /></div>
                <label class="wf-info-row"><span>数量</span><input type="number" min="0" v-model.number="rewardDlg.form.num"></label>
                <label class="wf-info-row"><span>强化</span>
                  <select v-model.number="rewardDlg.form.enhanceValue">
                    <option v-for="n in enhanceLevels" :key="'e'+n" :value="Number(n)">{{ n }}</option>
                  </select>
                </label>
                <label class="wf-info-row"><span>锻造</span>
                  <select v-model.number="rewardDlg.form.forgeLevel">
                    <option v-for="n in forgeLevels" :key="'f'+n" :value="Number(n)">{{ n }}</option>
                  </select>
                </label>
                <label class="wf-info-row"><span>耐久</span><input type="number" min="0" v-model.number="rewardDlg.form.endurance"></label>
                <label class="wf-info-row"><span>金币</span><input type="number" min="0" v-model.number="rewardDlg.form.gold"></label>
                <label class="wf-info-row wf-red-row">
                  <select v-model.number="rewardDlg.form.increaseType">
                    <option v-for="r in redTypes" :key="'r'+r.value" :value="Number(r.value)">{{ Number(r.value) ? r.label : '无红字' }}</option>
                  </select>
                  <input type="number" min="0" v-model.number="rewardDlg.form.increaseValue">
                </label>
                <div class="wf-mail-checks">
                  <label class="check"><input type="checkbox" v-model="rewardDlg.form.seal"> 封装</label>
                  <label class="check"><input type="checkbox" v-model="rewardDlg.form.topGrade"> 最上级</label>
                </div>
                <button class="btn primary wf-add-btn" type="button" @click="confirmReward">添加</button>
              </aside>
              <section class="wf-searcher">
                <div class="pane-head">代码查询器</div>
                <div class="searcher-bar">
                  <input type="text" v-model="rewardDlg.keyword" placeholder="输入关键字 按回车查询" @keydown.enter="searchRewardItems">
                  <button class="btn" type="button" @click="searchRewardItems" title="查询">查询</button>
                </div>
                <div class="ops-table wf-embed" v-loading="rewardDlg.loading">
                  <gm-table :data="rewardDlg.items" height="100%" highlight-current-row empty-text="未加载 PVF 时可手动填代码" :row-class-name="itemRowClass" @row-click="pickRewardItem">
                    <gm-col prop="name" label="物品名称" min-width="160" show-overflow-tooltip>
                      <template #default="{ row }">
                        <span class="item-cell">
                          <item-icon :id="row.id" :size="22" />
                          <item-name :id="row.id" :name="row.name" />
                        </span>
                      </template>
                    </gm-col>
                    <gm-col prop="id" label="代码" width="90" />
                  </gm-table>
                </div>
                <div class="wf-searcher-foot">
                  <label class="check"><input type="checkbox" v-model="rewardDlg.multi"> 允许多选</label>
                  <label class="check"><input type="checkbox" v-model="rewardDlg.noAutoMail"> 关闭邮件自动识别</label>
                </div>
              </section>
            </div>
          </div>
        </div>

        <div class="dlg-mask" v-if="schemeDlg.visible" @click.self="closeScheme">
          <div class="dlg wf xl" @click.stop>
            <h3>{{ schemeDlg.form && schemeDlg.form.id ? '编辑发放方案' : '添加发放方案' }}</h3>
            <div class="wf-dlg-body" v-if="schemeDlg.form">
              <div class="wf-form">
                <div class="pane-head">方案</div>
                <label class="row"><span>方案名</span><input type="text" v-model="schemeDlg.form.name"></label>
                <label class="check"><input type="checkbox" v-model="schemeDlg.form.enabled"> 启用此方案</label>
                <label class="check"><input type="checkbox" v-model="schemeDlg.form.sendOnline"> 发放在线玩家</label>
                <label class="check"><input type="checkbox" v-model="schemeDlg.form.sendChosen"> 发放天选之人</label>
                <label class="row" v-if="schemeDlg.form.sendChosen"><span>天选人数</span><input type="number" min="1" v-model.number="schemeDlg.form.chosenCount"></label>
                <label class="check"><input type="checkbox" v-model="schemeDlg.form.filterBot"> 过滤假人（内网 IP）</label>
                <label class="row"><span>等级</span><input type="number" min="1" v-model.number="schemeDlg.form.minLev" style="width:64px"><em class="sep">&ndash;</em><input type="number" min="1" v-model.number="schemeDlg.form.maxLev" style="width:64px"></label>
              </div>
              <div class="wf-form grow">
                <div class="pane-head">发放方式</div>
                <label class="check"><input type="radio" value="timed" v-model="schemeDlg.form.scheduleMode"> 按时间点</label>
                <div class="wf-sub" v-if="schemeDlg.form.scheduleMode === 'timed'">
                  <div class="wf-time-add">
                    <input type="text" v-model="schemeDlg.timeDraft" placeholder="09:00" @keydown.enter.prevent="addTime">
                    <button class="btn" type="button" @click="addTime">加时间点</button>
                  </div>
                  <div class="wf-times">
                    <span class="wf-chip" v-for="t in schemeDlg.form.times" :key="t">{{ t }} <button type="button" @click="removeTime(t)">×</button></span>
                    <span class="hint" v-if="!(schemeDlg.form.times || []).length">还没设时间点</span>
                  </div>
                  <label class="check"><input type="checkbox" v-model="schemeDlg.form.repeatDaily"> 每天重复</label>
                </div>
                <label class="check"><input type="radio" value="second" v-model="schemeDlg.form.scheduleMode"> 按秒</label>
                <div class="wf-sub" v-if="schemeDlg.form.scheduleMode === 'second'">
                  <label class="row"><span>每隔</span><input type="number" min="1" max="86400" v-model.number="schemeDlg.form.intervalSeconds"><span>秒</span></label>
                </div>
                <label class="check"><input type="radio" value="minute" v-model="schemeDlg.form.scheduleMode"> 按分钟</label>
                <div class="wf-sub" v-if="schemeDlg.form.scheduleMode === 'minute'">
                  <label class="row"><span>每隔</span><input type="number" min="1" max="1440" v-model.number="schemeDlg.form.intervalMinutes"><span>分钟</span></label>
                </div>
                <label class="check"><input type="radio" value="hour" v-model="schemeDlg.form.scheduleMode"> 按小时</label>
                <div class="wf-sub" v-if="schemeDlg.form.scheduleMode === 'hour'">
                  <label class="row"><span>每隔</span><input type="number" min="1" max="24" v-model.number="schemeDlg.form.intervalHours"><span>小时</span></label>
                </div>
                <div class="wf-sub">
                  <label class="row"><span>循环次数</span><input type="number" min="0" v-model.number="schemeDlg.form.loopCount"><span>0=无限</span></label>
                </div>
              </div>
            </div>
            <div class="dlg-actions">
              <button class="btn primary" type="button" @click="saveScheme">保存</button>
              <button class="btn" type="button" @click="closeScheme">取消</button>
            </div>
          </div>
        </div>

        <div class="dlg-mask" v-if="previewDlg.visible" @click.self="previewDlg.visible=false">
          <div class="dlg wf xl" @click.stop>
            <h3>{{ previewDlg.title }}</h3>
            <p class="dlg-note">{{ previewDlg.note || '只算不发' }} · 在线 {{ previewDlg.online.length }} / 天选 {{ previewDlg.chosen.length }}</p>
            <div class="wf-dlg-body">
              <div class="wf-form grow">
                <div class="pane-head">在线玩家</div>
                <div class="ops-table wf-embed">
                  <gm-table :data="previewDlg.online" height="240" empty-text="没有符合条件的在线玩家">
                    <gm-col prop="name" label="角色" />
                    <gm-col prop="account" label="账号" />
                    <gm-col prop="lev" label="等级" width="50" />
                    <gm-col prop="cno" label="CNO" width="80" />
                  </gm-table>
                </div>
              </div>
              <div class="wf-form grow">
                <div class="pane-head">天选之人</div>
                <div class="ops-table wf-embed">
                  <gm-table :data="previewDlg.chosen" height="240" empty-text="未勾选天选或无人可抽">
                    <gm-col prop="name" label="角色" />
                    <gm-col prop="account" label="账号" />
                    <gm-col prop="lev" label="等级" width="50" />
                    <gm-col prop="cno" label="CNO" width="80" />
                  </gm-table>
                </div>
              </div>
            </div>
            <div class="dlg-actions">
              <button class="btn" type="button" @click="previewDlg.visible=false">关闭</button>
            </div>
          </div>
        </div>
      </div>
    `,
  };

  window.PageItemSearch = {
    name: "page-item-search",
    mixins: [opsMixin],
    props: ["info", "current"],
    // select-char / select-account 走标准事件（index.html 上由 app 接）。
    // 以前这里直接调 this.$root.onSelectChar，$root 一改名就只有「全服搜索 → 打开」静默坏掉。
    emits: ["open", "select-char", "select-account"],
    data() {
      return {
        useInv: true,
        useCargo: true,
        useAccount: true,
        useMail: true,
        itemId: "",
        itemName: "",
        rows: [],
        total: 0,
        qtyTotal: 0,
        limited: false,
        allItemsMode: true,
        hasLoadedOnce: false,
        pulling: false,
        searching: false,
        // 服务端分页：默认每次只取当前页（50 条），避免全量传输与 DOM 渲染卡顿
        page: 1,
        pageSize: 30,
        pageCount: 1,
        pickedKey: "",
        sortCols: [
          { prop: "account", label: "账号" },
          { prop: "name", label: "角色" },
          { prop: "cno", label: "CID" },
          { prop: "uid", label: "UID" },
          { prop: "item_id", label: "代码" },
          { prop: "item_name", label: "物品" },
          { prop: "qty", label: "数量" },
        ],
        sortProp: "qty",
        sortOrder: "descending",
        // 当前物品种类（PVF），用来把物品栏的格子归到「消耗品/材料/…」子栏
        pvfType: 0,
        index: {
          ready: false,
          scanning: false,
          stale: false,
          exists: false,
          created_at: "",
          scanned_at: "",
          char_count: 0,
          row_count: 0,
          message: "",
        },
        job: {
          running: false,
          state: "idle",
          phase: "",
          current: 0,
          total: 0,
          percent: 0,
          changed: 0,
          skipped: 0,
          speed: 0,
          eta: 0,
          message: "",
          error: "",
        },
        picker: { visible: false, keyword: "", items: [], loading: false },
      };
    },
    computed: {
      busy() {
        return !!this.job.running || !!this.index.scanning;
      },
      locations() {
        const locs = [];
        if (this.useInv) locs.push("inventory");
        if (this.useCargo) locs.push("cargo");
        if (this.useAccount) locs.push("account_cargo");
        if (this.useMail) locs.push("mail");
        return locs;
      },
      /** 代码→名字一次查清，保证「输入代码敲回车」是纯搜索，不会先跳一次名字。 */
      nameText() {
        if (!this.itemName) return "";
        const label = this.itemName === String(this.itemId) ? "代码 " + this.itemId : this.itemName;
        return label + "（" + this.itemId + "）";
      },
      cacheText() {
        if (!this.index.exists) return "尚未建立";
        const created = this.index.created_at || this.index.scanned_at;
        const updated = this.index.scanned_at;
        const parts = ["创建时间 " + created];
        if (updated && updated !== created) parts.push("最近更新 " + updated);
        if (this.index.char_count) parts.push(this.index.char_count + " 角色");
        if (this.index.row_count) parts.push(this.index.row_count + " 条");
        if (this.index.stale) parts.push("不是当前数据库");
        return parts.join(" · ");
      },
      statusText() {
        if (this.searching) return "正在加载 " + (this.nameText || "全服物品排序…");
        if (this.itemId && this.rows.length) {
          return (
            this.nameText +
            " · " +
            this.total +
            " 人/仓持有 · 合计 " +
            this.qtyTotal +
            " · 双击行或点「打开」直达该角色背包"
          );
        }
        if (this.itemId && this.total) return this.nameText + " · " + this.total + " 人/仓持有";
        if (this.allItemsMode && this.rows.length) {
          return (
            "全服物品玩家排序（本地索引分页，零数据库负载） · 共 " +
            this.total +
            " 条持有记录 · 合计数量 " +
            this.qtyTotal +
            " · 双击行或点「打开」定位角色"
          );
        }
        if (!this.index.exists) return "先点「建立索引」拉取一次全服数据；建完后将默认分页展示全服物品玩家排序。";
        if (this.index.stale) return "这份缓存不是当前数据库的，请点「重新建立索引」。";
        return "只查询本地索引缓存，不访问线上数据库。留空搜索框可查看全服物品数量排行。";
      },
      progressText() {
        // 进度条文案走共用函数（与炸角色同一份）
        return U.jobProgressText(this.job, { busy: this.busy });
      },
      rowRangeText() {
        if (!this.total) return "0 条";
        const start = (this.page - 1) * this.pageSize + 1;
        const end = Math.min(this.total, start + this.rows.length - 1);
        return start + "-" + end + " / 共 " + this.total + " 条";
      },
    },
    mounted() {
      const wrap = this.$refs.isWrap;
      if (wrap) {
        this._fitReady = false;
        this._fit = U.watchFitRows(wrap, (n) => this.onFitRows(n));
        this._unwheel = U.wheelPager(wrap, (d) => {
          if (this.searching) return false; // 上一页还在取：滚轮那边下一帧再试，格数不丢
          this.goPage(this.page + d);
        });
        this._fitReady = true;
      }
      this.initLoad();
      this.pullJob();
    },
    activated() {
      if (this.busy) this.startPoll();
      this.initLoad();
      this.pullJob();
    },
    deactivated() {
      this.stopPoll();
    },
    beforeUnmount() {
      this.stopPoll();
      if (this._fit) this._fit.stop();
      if (this._unwheel) this._unwheel();
      clearTimeout(this._fitTimer);
    },
    methods: {
      /** 每页条数 = 表格区能放下的行数，窗口一变按新条数重取当前位置那页。 */
      onFitRows(n) {
        const start = (this.page - 1) * this.pageSize;
        this.pageSize = n;
        this.page = Math.floor(start / n) + 1;
        if (!this._fitReady || !this.hasLoadedOnce) return;
        clearTimeout(this._fitTimer);
        this._fitTimer = setTimeout(() => {
          if (this.index.exists && !this.searching) this.fetchPage(this.page);
        }, 150);
      },
      toggleSort(prop) {
        let order = "descending";
        if (this.sortProp === prop) order = this.sortOrder === "descending" ? "ascending" : "";
        this.onSortChange({ prop, order });
      },
      sortMark(prop) {
        if (this.sortProp !== prop) return "";
        return this.sortOrder === "ascending" ? " ↑" : " ↓";
      },
      startPoll() {
        U.startTimer(this, "job", () => this.pullJob(), 280);
      },
      stopPoll() {
        U.stopTimer(this, "job");
      },
      applyJob(data) {
        if (!data) return;
        const keys = ["running", "state", "phase", "current", "total", "percent", "changed", "skipped", "speed", "eta", "message", "error"];
        keys.forEach((key) => {
          if (data[key] != null) this.job[key] = data[key];
        });
        if (data.running) this.startPoll();
        else this.stopPoll();
      },
      async initLoad() {
        if (this._initLoading) return;
        this._initLoading = true;
        try {
          await this.pullStatus();
          if (this.index.exists && !this.busy && !this.hasLoadedOnce) {
            await this.fetchPage(1);
          }
        } finally {
          this._initLoading = false;
        }
      },
      async pullStatus() {
        try {
          const data = await window.gmApi.call("item_search_status");
          if (data) Object.assign(this.index, data);
        } catch (err) {
          /* 未连库时忽略 */
        }
      },
      async pullJob() {
        if (this.pulling) return;
        this.pulling = true;
        try {
          const data = await window.gmApi.call("item_search_poll");
          this.applyJob(data);
          if (!data || !data.running) await this.pullStatus();
        } catch (err) {
          /* 轮询失败不打断 */
        } finally {
          this.pulling = false;
        }
      },
      async searchPicker() {
        this.picker.loading = true;
        try {
          const data = await window.gmApi.call("search_items", this.picker.keyword || "", 200);
          this.picker.items = (data && data.items) || [];
          if (!this.picker.items.length) U.toast("info", "PVF 里没有匹配的物品");
        } catch (err) {
          this.picker.items = [];
          U.toast("error", U.errText(err));
        } finally {
          this.picker.loading = false;
        }
      },
      /** 点一行代码：只填代码 + 切回搜索页，不做任何确认框。 */
      pickItem(row, search) {
        if (!row) return;
        this.itemId = String(row.id || "");
        this.itemName = row.name || "";
        this.picker.visible = false;
        if (search) this.runQuery();
      },
      async openSearchPicker() {
        // 「搜全服」按钮：先给结果，结果里再决定填哪个代码
        if (!U.requirePvf(this.info)) return;
        this.picker.visible = true;
        this.picker.keyword = String(this.itemId || "").trim();
        await this.searchPicker();
      },
      async ensureIndex() {
        await this.pullStatus();
        if (this.index.ready) return true;
        if (this.busy) {
          U.toast("warning", "正在建立本地缓存，请稍候");
          return false;
        }
        if (this.index.stale) {
          U.toast("warning", "本地缓存不是当前数据库的，请先点「重新建立索引」");
          return false;
        }
        U.toast("warning", "还没有本地缓存，请先点「建立索引」");
        return false;
      },
      async buildIndex() {
        if (!U.requireDb(this.info)) return false;
        if (this.busy) return false;
        const ok = await U.confirm(
          "第一次会从游戏库只把背包、仓库、账号仓整表拷到本机（各只读一遍），然后在本地拆包。拷表期间生产库不再被逐角色查询，拆包阶段完全不访问游戏库。确认开始？",
          "建立索引",
          "warning"
        );
        if (!ok) return false;
        return this.startScan();
      },
      async reloadIndex() {
        if (!U.requireDb(this.info)) return false;
        if (this.busy) return false;
        const when = this.index.created_at || this.index.scanned_at || "未知";
        const ok = await U.confirm(
          "当前缓存创建时间：" +
            when +
            "。将按变更增量更新到最新（没改过的背包不拆包）。确认重新建立？",
          "重新建立索引",
          "warning"
        );
        if (!ok) return false;
        return this.startScan();
      },
      async startScan() {
        try {
          const data = await window.gmApi.call("item_search_start_scan");
          this.applyJob(data);
          this.startPoll();
          return true;
        } catch (err) {
          U.toast("error", U.errText(err));
          return false;
        }
      },
      async cancelScan() {
        try {
          const data = await window.gmApi.call("item_search_cancel");
          this.applyJob(data);
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      /**
       * 一个请求拿回「名字 + 结果」，不再先跳一次物品名再搜。
       * 非数字关键词（用代码查询器搜名字后选了代码也一样）先解析成代码再查。
       */
      async runQuery(keyword) {
        const raw = String(keyword == null ? this.itemId : keyword).trim();
        if (!raw) {
          this.itemId = "";
          this.itemName = "";
          this.pvfType = 0;
          await this.fetchPage(1);
          return;
        }
        const typed = /^\d+$/.test(raw);
        if (!typed) {
          if (!U.requirePvf(this.info)) return;
          try {
            const found = await window.gmApi.call("search_items", raw, 200);
            const items = (found && found.items) || [];
            if (!items.length) {
              U.toast("warning", "PVF 里没有「" + raw + "」");
              return;
            }
            if (items.length > 1) {
              this.picker.visible = true;
              this.picker.keyword = raw;
              await this.searchPicker();
              U.toast("info", "匹配到 " + items.length + " 条，从代码查询器里点一条");
              return;
            }
            this.itemId = String(items[0].id);
            this.itemName = items[0].name || "";
          } catch (err) {
            U.toast("error", U.errText(err));
            return;
          }
        }
        await this.fetchPage(1);
      },
      async resetToAll() {
        this.itemId = "";
        this.itemName = "";
        this.pvfType = 0;
        this.sortProp = "qty";
        this.sortOrder = "descending";
        await this.fetchPage(1);
      },
      onFilterChanged() {
        if (!this.index.exists || this.busy) return;
        this.fetchPage(1);
      },
      goPage(next) {
        const target = Math.max(1, Math.min(this.pageCount, Number(next) || 1));
        if (target === this.page && this.hasLoadedOnce) return;
        this.fetchPage(target);
      },
      changePageSize() {
        this.fetchPage(1);
      },
      async fetchPage(targetPage) {
        if (!this.locations.length) {
          U.toast("warning", "请至少勾选一个搜索位置");
          return;
        }
        if (!this.index.exists) {
          await this.pullStatus();
          if (!this.index.exists) {
            U.toast("warning", "还没有本地缓存，请先点「建立索引」");
            return;
          }
        }
        const raw = String(this.itemId || "").trim();
        const id = /^\d+$/.test(raw) ? Number(raw) : 0;
        const page = Math.max(1, Number(targetPage || this.page || 1));
        this.searching = true;
        try {
          const data = await window.gmApi.call(
            "item_search",
            id,
            this.locations,
            0,
            page,
            this.pageSize,
            this.sortProp || "qty",
            this.sortOrder || "descending"
          );
          const itemId = (data && data.item_id) || id;
          const itemName = (data && data.item_name) || (id > 0 ? this.itemName : "") || "";
          this.rows = ((data && data.rows) || []).map((row, idx) => ({
            ...row,
            row_key: row.row_key || ((row.cno || 0) + ":" + (row.uid || 0) + ":" + (row.item_id || itemId || idx)),
            item_id: row.item_id || itemId,
            item_name: row.item_name || itemName,
          }));
          this.total = Number((data && data.total) || 0);
          this.qtyTotal = Number((data && data.qty_total) || 0);
          this.page = Number((data && data.page) || page);
          this.pageCount = Math.max(1, Number((data && data.page_count) || 1));
          if (this._fit) this.$nextTick(() => this._fit.check());
          this.allItemsMode = !!(data && data.all_items) || id <= 0;
          this.limited = !!(data && data.limited);
          this.hasLoadedOnce = true;
          if (id > 0 && itemName) this.itemName = itemName;
          else if (id <= 0) this.itemName = "";
          if (id > 0) await this.loadPvfType();
          else this.pvfType = 0;
          if (this.rows.length && window.gmItem && window.gmItem.prefetchIcons) {
            window.gmItem.prefetchIcons(this.rows.map((r) => r.item_id));
          }
          if (!this.rows.length && id > 0) U.toast("info", "没有人持有这件物品");
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.searching = false;
        }
      },
      /** 查一次物品种类：全服搜索的结果行没有 type，背包子栏要靠它推。 */
      async loadPvfType() {
        const id = Number(this.itemId || 0);
        if (!id) {
          this.pvfType = 0;
          return;
        }
        try {
          const data = await window.gmApi.call("get_item_info", id);
          this.pvfType = (data && data.found && Number(data.type)) || 0;
        } catch (err) {
          this.pvfType = 0;
        }
      },
      /** 表头排序：交由服务端按全量结果重排并返回当前页。 */
      onSortChange({ prop, order }) {
        this.sortProp = order ? prop : "qty";
        this.sortOrder = order || "descending";
        if (this.index.exists && !this.busy) {
          this.fetchPage(1);
        }
      },
      /** 选中一行的第一个槽位（穿戴栏/时装/宠物/邮件没有槽位号，退回该栏的格子）。 */
      firstSlot(row, preferredLoc) {
        if (!row) return null;
        const slots = row.slots || [];
        if (!slots.length) return null;
        if (preferredLoc) {
          const hit = slots.find((item) => item.loc === preferredLoc);
          if (hit) return hit;
        }
        return slots[0];
      },
      /**
       * 槽位 → 背包/高级编辑的行键 + 子栏。
       * 穿戴栏/时装/宠物/邮件在背包里是 `row:{table}:{ui_id}`，没有槽位号，
       * 只能定位到那个角色的那一栏；blob 栏才是 `{blob_key}:{slot}`。
       */
      slotTarget(row, slot) {
        if (!slot) {
          return { key: "", tab: "all", hint: row && row.cno ? "" : "（账号仓库，只能定位到账号）" };
        }
        if (slot.loc === "mail") return { key: "", tab: "mail", hint: "邮件" };
        if (slot.loc === "equipslot") return { key: "", tab: "wear", hint: "穿戴栏" };
        if (slot.loc === "creature") return { key: "", tab: "pet-eq", hint: "宠物装备" };
        const typeId = Number((row && row.item_type) || this.pvfType || 0);
        const tab = U.itemTabIndex({ blob_key: slot.loc, slot: slot.slot, type: typeId });
        return { key: slot.loc + ":" + slot.slot, tab, hint: (slot.part || "") + " " + slot.slot };
      },
      /** 打开：顶部搜账号 + 选中角色 + 背包定位到这一格。 */
      async openInBackpack(row) {
        if (!row) return;
        if (!row.cno) {
          if (!U.requireAccount(row)) return;
          this.$emit("select-account", { uid: row.uid, name: row.account || "" });
          this.$root.openPage("account", U.accountFocus(row, { innerTab: "backpack" }));
          return;
        }
        const slot = this.firstSlot(row, "inventory");
        const target = this.slotTarget(row, slot);
        this.selectChar(row);
        this.$root.openPage(
          "account",
          U.accountFocus(row, { innerTab: "backpack", key: target.key, tab: target.tab, slot: slot ? slot.slot : 0 })
        );
        U.log("打开 " + U.formatChar(row) + (target.hint ? " · " + target.hint : ""), "info", "全服搜索");
      },
      /** 顶部当前角色切到结果行这个角色（背包与顶栏永远同一个角色）。 */
      selectChar(row) {
        this.$emit("select-char", {
          cno: row.cno,
          uid: row.uid,
          name: row.name,
          account: row.account,
        });
      },
    },
    watch: {
      "job.running"(running, prev) {
        if (prev && !running && this.job.state === "done" && this.job.phase === "done") {
          this._searchAfter = false;
          this.pullStatus().then(() => this.fetchPage(1));
        }
      },
    },
    template: `
      <div class="ops-workspace page-item-search">
        <div class="ops-bar cache-bar is-cache-bar">
          <span class="search-label">本地缓存</span>
          <span class="cache-time" :class="{ empty: !index.exists, warn: index.stale }">{{ cacheText }}</span>
          <span class="spacer"></span>
          <button class="btn primary" type="button" v-if="!index.exists" :disabled="busy" @click="buildIndex">建立索引</button>
          <button class="btn primary" type="button" v-else :disabled="busy" @click="reloadIndex">重新建立索引</button>
          <button class="btn danger" type="button" :disabled="!busy" @click="cancelScan">取消</button>
          <button class="btn" type="button" :disabled="searching || !index.exists" @click="fetchPage(page)">刷新</button>
        </div>
        <div class="ops-bar is-search-bar">
          <span class="search-label">全服搜索</span>
          <div class="is-loc-checks">
            <label class="check"><input type="checkbox" v-model="useInv" @change="onFilterChanged">背包</label>
            <label class="check"><input type="checkbox" v-model="useCargo" @change="onFilterChanged">仓库</label>
            <label class="check"><input type="checkbox" v-model="useAccount" @change="onFilterChanged">账号仓</label>
            <label class="check"><input type="checkbox" v-model="useMail" @change="onFilterChanged">邮件</label>
          </div>
          <input class="code-input" type="text" v-model="itemId" placeholder="物品代码或名称（空=全服排行）" @keydown.enter="runQuery()">
          <span class="hint item-cell is-picked-name" v-if="itemName"><item-icon :id="itemId" :size="18" />{{ nameText }}</span>
          <button class="btn primary" type="button" :disabled="searching" @click="runQuery()">搜索</button>
          <button class="btn" type="button" :disabled="searching || !index.exists" @click="resetToAll">全服排行</button>
          <button class="btn" type="button" title="按物品名查代码，点一行直接搜全服" @click="openSearchPicker">代码查询</button>
        </div>
        <div class="ops-hint">{{ statusText }}</div>
        <div class="crash-progress" v-if="busy || job.state === 'error'">
          <div class="crash-progress-bar"><span :style="{ width: (job.percent || 0) + '%' }"></span></div>
          <div class="crash-progress-text">
            <span>{{ progressText }}</span>
            <span class="muted" v-if="job.state === 'done'">完成</span>
            <span class="muted" v-else-if="job.state === 'error'">失败</span>
            <span class="muted" v-else-if="busy">进行中</span>
          </div>
        </div>
        <div class="is-body">
          <div class="ops-table is-table mt-wrap" ref="isWrap" :class="{ busy: searching }">
            <table class="mt mt-items">
              <colgroup>
                <col style="width:52px"><col style="width:110px"><col style="width:100px"><col style="width:64px"><col style="width:84px"><col style="width:88px"><col><col style="width:96px"><col style="width:120px"><col style="width:52px">
              </colgroup>
              <thead><tr>
                <th class="no"></th>
                <th v-for="c in sortCols" :key="c.prop" class="th-sort" @click="toggleSort(c.prop)">{{ c.label }}{{ sortMark(c.prop) }}</th>
                <th>持有位置</th><th></th>
              </tr></thead>
              <tbody>
                <tr
                  v-for="(row, ri) in rows"
                  :key="row.row_key"
                  :class="{ on: pickedKey === row.row_key }"
                  @click="pickedKey = row.row_key"
                  @dblclick="openInBackpack(row)"
                >
                  <td class="no">{{ (page - 1) * pageSize + ri + 1 }}</td>
                  <td :title="row.account">{{ row.account }}</td>
                  <td :title="row.name">{{ row.name }}</td>
                  <td>{{ row.cno }}</td>
                  <td>{{ row.uid }}</td>
                  <td>{{ row.item_id }}</td>
                  <td class="td-item"><item-icon :id="row.item_id" :size="20" /><item-name :id="row.item_id" :name="row.item_name" :rarity="row.rarity" /></td>
                  <td class="td-num">{{ row.qty }}</td>
                  <td :title="row.detail">{{ row.detail }}</td>
                  <td class="td-act"><button class="tbtn" type="button" @click.stop="openInBackpack(row)">打开</button></td>
                </tr>
              </tbody>
            </table>
            <div class="mt-empty" v-if="!rows.length && !searching">无</div>
          </div>
        </div>
        <div class="searcher-page" v-if="total > 0">
          <span class="is-page-summary">共 {{ total }} 条 · 合计 {{ qtyTotal }}</span>
          <span class="spacer"></span>
          <button class="btn" type="button" :disabled="page <= 1 || searching" @click="goPage(1)">首页</button>
          <button class="btn" type="button" :disabled="page <= 1 || searching" @click="goPage(page - 1)">上一页</button>
          <span class="is-page-info">第 {{ page }}/{{ pageCount }} 页 · {{ rowRangeText }}</span>
          <button class="btn" type="button" :disabled="page >= pageCount || searching" @click="goPage(page + 1)">下一页</button>
          <button class="btn" type="button" :disabled="page >= pageCount || searching" @click="goPage(pageCount)">末页</button>
        </div>
        <div class="dlg-mask" v-if="picker.visible" @click.self="picker.visible=false">
          <div class="dlg item-pick" @click.stop>
            <h3>代码查询</h3>
            <p class="dlg-note">和邮件页同一套 search_items。点「查全服」直接搜这个代码，其余按钮只填代码。</p>
            <div class="ops-bar">
              <input type="text" v-model="picker.keyword" placeholder="物品名或代码" @keydown.enter="searchPicker">
              <button class="btn primary" type="button" @click="searchPicker">查询</button>
            </div>
            <div class="ops-table" v-loading="picker.loading">
              <gm-table :data="picker.items" height="280" highlight-current-row empty-text="没有匹配" :row-class-name="itemRowClass" @row-dblclick="pickItem($event, true)">
                <gm-col prop="name" label="物品名称" min-width="160" show-overflow-tooltip>
                  <template #default="{ row }">
                    <span class="item-cell">
                      <item-icon :id="row.id" :size="22" />
                      <item-name :id="row.id" :name="row.name" />
                    </span>
                  </template>
                </gm-col>
                <gm-col prop="id" label="代码" width="90" />
                <gm-col label="" width="132">
                  <template #default="{ row }">
                    <button class="btn mini-btn" type="button" @click="pickItem(row, false)">填入</button>
                    <button class="btn mini-btn primary" type="button" @click="pickItem(row, true)">查全服</button>
                  </template>
                </gm-col>
              </gm-table>
            </div>
            <div class="dlg-actions">
              <button class="btn" type="button" @click="picker.visible=false">关闭</button>
            </div>
          </div>
        </div>
      </div>
    `,
  };


  bind("page-launcher", window.PageLauncher);
  bind("page-backup", window.PageBackup);
  bind("page-char-backup", window.PageCharBackup);
  bind("page-event", window.PageEvent);
  bind("page-server", window.PageServer);
  bind("page-quest", window.PageQuest);
  bind("page-crash", window.PageCrash);
  bind("page-misc", window.PageMisc);
  bind("page-welfare", window.PageWelfare);
  bind("page-item-search", window.PageItemSearch);
})();
