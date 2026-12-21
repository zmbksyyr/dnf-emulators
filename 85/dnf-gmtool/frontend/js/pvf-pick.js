/**
 * 「复制 PVF」源文件选择（登录器页 + 悬浮登录器共用的 Vue mixin）：
 *   选一个目录 → 列出里面所有 .pvf 给用户挑，默认 Script.pvf；下拉里还有历史选择（别的目录选过的）。
 *   不管选中的文件叫什么，复制到客户端时后端一律改名 Script.pvf（客户端只认这个名字）。
 * 宿主组件要有：this.form（含 pvf_dir / pvf_source_path）、async this.save()、this.pvfSay(text, isErr)。
 * 后端：launcher_list_pvf(dir) / launcher_pick_pvf_dir，选择结果随 launcher_save_settings 保存。
 */
(function () {
  function baseName(p) {
    var s = String(p || "").replace(/[\\/]+$/, "");
    var i = Math.max(s.lastIndexOf("\\"), s.lastIndexOf("/"));
    return i >= 0 ? s.slice(i + 1) : s;
  }
  function dirName(p) {
    var s = String(p || "");
    var i = Math.max(s.lastIndexOf("\\"), s.lastIndexOf("/"));
    return i > 0 ? s.slice(0, i) : "";
  }
  function sizeText(n) {
    n = Number(n) || 0;
    if (n >= 1048576) return (n / 1048576).toFixed(1) + "MB";
    if (n >= 1024) return Math.round(n / 1024) + "KB";
    return n + "B";
  }
  function same(a, b) {
    return String(a || "").toLowerCase() === String(b || "").toLowerCase();
  }

  window.GmPvfPick = {
    data: function () {
      return { pvfFiles: [], pvfHistory: [], pvfDirList: [], pvfErr: "", pvfLoadedDir: null };
    },
    computed: {
      pvfOptions: function () {
        var cur = this.form.pvf_source_path || "";
        var inDir = this.pvfFiles.map(function (f) {
          return { path: f.path, label: f.name + "（" + sizeText(f.size) + " · " + f.mtime + "）" };
        });
        var hist = this.form.pvf_history || this.pvfHistory;
        var others = hist.filter(function (p) {
          return !inDir.some(function (f) { return same(f.path, p); });
        }).map(function (p) {
          return { path: p, label: baseName(p) + "（" + dirName(p) + "）" };
        });
        var known = inDir.concat(others).some(function (o) { return same(o.path, cur); });
        return {
          inDir: inDir,
          history: others,
          missing: cur && !known ? cur : "",
        };
      },
      /** 最近目录（最近在前）。 */
      pvfDirs: function () {
        return this.form.pvf_dir_history || this.pvfDirList;
      },
      pvfHint: function () {
        if (this.form.pvf_source_path) return "";
        if (this.pvfErr) return this.pvfErr;
        return this.form.pvf_dir ? "请选择" : "未设置（用工具当前加载的 PVF）";
      },
    },
    watch: {
      "form.pvf_dir": function () {
        this.loadPvfList();
      },
    },
    mounted: function () {
      this.loadPvfList();
    },
    methods: {
      pvfBaseName: baseName,
      pvfSame: same,
      openPvfDir: function () {
        if (this.form.pvf_dir) window.gmApi.call("open_path", this.form.pvf_dir).catch(function () {});
      },
      loadPvfList: async function () {
        var dir = this.form.pvf_dir || "";
        try {
          var data = await window.gmApi.call("launcher_list_pvf", dir);
          if ((this.form.pvf_dir || "") !== dir) return; // 期间目录又变了，以后一次为准
          this.pvfFiles = (data && data.files) || [];
          this.pvfHistory = (data && data.history) || [];
          this.pvfDirList = (data && data.dir_history) || [];
          this.pvfErr = (data && data.error) || "";
          this.pvfLoadedDir = dir;
          // 还没选：默认选 Script.pvf（没有就选最新的）
          if (!this.form.pvf_source_path && data && data.selected) {
            this.form.pvf_source_path = data.selected;
            await this.save();
          }
          if (typeof this.onPvfListLoaded === "function") this.onPvfListLoaded();
        } catch (err) {
          this.pvfErr = (err && err.message) || String(err);
        }
      },
      pickPvfDir: async function () {
        try {
          var r = await window.gmApi.call("launcher_pick_pvf_dir");
          if (!r || r.cancelled || !r.path) return;
          this.setPvfDir(r.path);
        } catch (err) {
          this.pvfSay((err && err.message) || String(err), true);
        }
      },
      /** 换目录：清掉旧选择，列表加载后自动默认 Script.pvf。目录输入框用 :value + @change 调这里（别用 v-model，免得每敲一个字都去列目录）。 */
      setPvfDir: function (dir) {
        dir = String(dir || "").trim();
        if (same(dir, this.form.pvf_dir)) return;
        this.form.pvf_dir = dir;
        if (!same(dirName(this.form.pvf_source_path), dir)) this.form.pvf_source_path = "";
        this.save();
      },
      onPvfDirChange: function (ev) {
        this.setPvfDir(ev && ev.target ? ev.target.value : this.form.pvf_dir);
      },
      onPvfPick: async function (path) {
        if (!path) return;
        var dir = dirName(path);
        this.form.pvf_source_path = path;
        if (!same(dir, this.form.pvf_dir)) this.form.pvf_dir = dir; // 从历史里选了别的目录：目录跟着切过去
        await this.save();
        this.pvfSay("复制源：" + baseName(path) + "（复制后叫 Script.pvf）");
      },
    },
  };
})();
