/** 悬浮登录器（launcher.html）：登陆 / 注册 / 功能区（客户端目录）/ 隐藏的密钥页。 */
(function () {
  function errText(err) {
    return (err && err.message) || String(err || "失败");
  }

  function fitZoom() {
    var w = window.innerWidth || 511;
    document.body.style.zoom = String(Math.max(0.5, w / 511));
  }
  fitZoom();
  window.addEventListener("resize", fitZoom);

  var timer = null;

  var vmRoot = Vue.createApp({
    mixins: [window.GmPvfPick],
    data: function () {
      return {
        view: "login", // login | set | key
        showReg: false,
        busy: false,
        msg: "",
        msgErr: false,
        form: {
          server_address: "",
          client_dir: "",
          pvf_dir: "",
          pvf_source_path: "",
          pvf_history: [],
          pvf_dir_history: [],
          account: "",
          password: "",
          remember_password: true,
          kill_dnf: false,
          copy_pvf: false,
          fixed_token: "",
          token_mode: "public",
          public_key: "",
          private_key: "",
          give_cera: false,
          give_cera_point: false,
          give_avatar_coin: false,
        },
        reg: { account: "", password: "" },
      };
    },
    mounted: function () {
      var self = this;
      this.load();
      // 主工具里改了配置 → 这里跟着刷新
      if (window.gmOn) window.gmOn("launcher", function () { self.load(); });
    },
    methods: {
      pvfSay: function (text, isErr) {
        this.say(text, isErr);
      },
      say: function (text, isErr) {
        var self = this;
        this.msg = text || "";
        this.msgErr = !!isErr;
        if (timer) clearTimeout(timer);
        timer = setTimeout(function () { self.msg = ""; }, isErr ? 6000 : 3000);
      },
      apply: function (data) {
        var f = this.form;
        Object.keys(f).forEach(function (k) {
          if (data && data[k] !== undefined && data[k] !== null) f[k] = data[k];
        });
      },
      payload: function (extra) {
        var p = {};
        var f = this.form;
        Object.keys(f).forEach(function (k) { p[k] = f[k]; });
        p._from = window.__MB_PREFIX__ || "ln_";
        return Object.assign(p, extra || {});
      },
      load: async function () {
        try {
          this.apply(await window.gmApi.call("launcher_get_settings"));
        } catch (err) {
          this.say(errText(err), true);
        }
      },
      save: async function () {
        try {
          var pwd = this.form.password;
          this.apply(await window.gmApi.call("launcher_save_settings", this.payload()));
          this.form.password = pwd;
        } catch (err) {
          this.say(errText(err), true);
        }
      },
      login: async function () {
        if (this.busy) return;
        this.busy = true;
        this.say(this.form.copy_pvf ? "检查PVF…" : "启动中…");
        try {
          var data = await window.gmApi.call("launcher_launch", this.payload({ use_fixed_token: false, login_by: "account" }));
          this.say((data && data.message) || "已启动");
        } catch (err) {
          this.say(errText(err), true);
        } finally {
          this.busy = false;
        }
      },
      register: async function () {
        if (this.busy) return;
        this.busy = true;
        try {
          var pwd = String(this.reg.password || "");
          var data = await window.gmApi.call(
            "launcher_register",
            this.reg.account, pwd, pwd, "",
            this.form.give_cera, this.form.give_cera_point, this.form.give_avatar_coin
          );
          this.form.account = this.reg.account;
          this.form.password = pwd;
          this.reg = { account: "", password: "" };
          this.showReg = false;
          this.say((data && data.message) || "注册成功");
          this.save();
        } catch (err) {
          this.say(errText(err), true);
        } finally {
          this.busy = false;
        }
      },
      pickDir: async function () {
        try {
          var r = await window.gmApi.call("launcher_pick_client_dir");
          if (!r || r.cancelled || !r.path) return;
          this.form.client_dir = r.path;
          await this.save();
        } catch (err) {
          this.say(errText(err), true);
        }
      },
      copyPvf: async function () {
        if (this.busy) return;
        this.busy = true;
        this.say("检查PVF…");
        try {
          await this.save();
          var data = await window.gmApi.call("launcher_copy_pvf", { client_dir: this.form.client_dir });
          this.say((data && data.message) || "完成");
        } catch (err) {
          this.say(errText(err), true);
        } finally {
          this.busy = false;
        }
      },
      importDir: async function () {
        try {
          var picked = await window.gmApi.call("launcher_pick_config_dir");
          if (!picked || picked.cancelled || !picked.path) return;
          this.apply(await window.gmApi.call("launcher_import_config", picked.path));
          this.say("已导入");
        } catch (err) {
          this.say(errText(err), true);
        }
      },
    },
  }).mount("#app");
  window.__lnVm = vmRoot;
})();
