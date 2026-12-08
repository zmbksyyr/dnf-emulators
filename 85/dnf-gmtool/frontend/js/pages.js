/** 页面组件。共用函数清单：共用函数.md。用 window.gmUtil / window.gmItem，不要再写 toast/选角色。 */
(function () {
  const U = window.gmUtil;
  const I = window.gmItem;

  const MailPanel = {
    name: "mail-panel",
    mixins: [window.GmUI.ctxMixin],
    props: ["info", "current", "active"],
    emits: ["open-inner"],
    data() {
      return {
        wallet: U.emptyWallet(),
        walletLoading: false,
        walletKey: "",
        walletOpen: false,
        ratio: 1,
        chargeAmount: 1,
        chargeUnit: "点",
        chargeKind: "cera",
        walletKinds: I.walletKinds,
        clearKind: "cera",
        mailTypes: I.mailTypes,
        redTypes: I.redTypes,
        rarities: I.rarities,
        filters: {
          keyword: "",
          category: "all",
          min_level: "",
          max_level: "",
          rarity: -1,
          job: "",
        },
        categories: [
          { key: "all", label: "全部物品", group: "总览", count: 0 },
        ],
        itemLoading: false,
        items: [],
        itemTotal: 0,
        itemPage: 1,
        itemPageSize: 35,
        itemPageCount: 1,
        pvfLoaded: false,
        sending: false,
        catW: 136,
        pickedId: 0,
        sendDlg: {
          visible: false,
          customMode: false,
          targetMode: "char",
          sender: "测试发件人",
          meta: null,
          mail: I.emptyMail(),
        },
      };
    },
    computed: {
      enhanceOptions() {
        return I.enhanceLevels;
      },
      forgeOptions() {
        return I.forgeLevels;
      },
      categoryGroups() {
        const groups = [];
        const map = {};
        (this.categories || []).forEach((c) => {
          const g = c.group || "其他";
          if (!map[g]) {
            map[g] = { name: g, items: [] };
            groups.push(map[g]);
          }
          map[g].items.push(c);
        });
        return groups;
      },
      dlgItemIdNum() {
        return Number((this.sendDlg.mail && this.sendDlg.mail.item_id) || 0);
      },
      dlgStackLimit() {
        const m = this.sendDlg.meta;
        if (!m) return 1000;
        if (m.type === 1 || m.is_avatar || m.type === 5 || m.type === 6 || m.type === 8) return 1;
        return Math.max(1, Number(m.stack_limit || 1));
      },
      dlgQuickQtys() {
        const lim = this.dlgStackLimit;
        if (lim <= 1) return [1, 3, 5, 9];
        const base = [1, 10, 100, 1000];
        if (base.indexOf(lim) < 0 && lim > 1) base.push(lim);
        return base.filter((n) => n > 0 && n <= Math.max(lim, 1000000));
      },
      dlgCharOptionLabel() {
        if (this.current && Number(this.current.cno) > 0) {
          const nm = this.current.name || ("角色#" + this.current.cno);
          return nm + "  " + this.current.cno;
        }
        return "未选角色";
      },
    },
    watch: {
      "current.cno"() {
        if (this.active === false) {
          this._needsWallet = true;
          return;
        }
        this.loadWallet();
      },
      "current.uid"() {
        if (this.active === false) {
          this._needsWallet = true;
          return;
        }
        this.loadWallet();
      },
      "info.pvf_loaded"(val) {
        if (!val) return;
        if (this.active === false) {
          this._needsCatalog = true;
          return;
        }
        this.queryCatalog(true);
      },
      active(val) {
        if (!val) return;
        if (this._needsWallet) {
          this._needsWallet = false;
          this.loadWallet();
        }
        if (this._needsCatalog) {
          this._needsCatalog = false;
          this.queryCatalog(true);
        }
      },
    },
    mounted() {
      const wrap = this.$refs.catWrap;
      if (wrap) {
        this._fitReady = false;
        this._fit = U.watchFitRows(wrap, (n) => this.onFitRows(n), { min: 10 }); // 后端每页最少 10 条
        this._unwheel = U.wheelPager(wrap, (d) => {
          if (this.itemLoading) return false; // 上一页还在取：滚轮那边下一帧再试，格数不丢
          this.goPage(this.itemPage + d);
        });
        this._fitReady = true;
      }
      this.loadWallet();
      this.queryCatalog(true);
    },
    beforeUnmount() {
      if (this._fit) this._fit.stop();
      if (this._unwheel) this._unwheel();
      clearTimeout(this._fitTimer);
    },
    methods: {
      /** 每页条数 = 表格区能放下的行数；窗口一变就按新条数重取当前位置那页。 */
      onFitRows(n) {
        const start = (this.itemPage - 1) * this.itemPageSize;
        this.itemPageSize = n;
        this.itemPage = Math.floor(start / n) + 1;
        if (!this._fitReady) return; // 挂载时首次量出来，接下来 mounted 自己会查
        clearTimeout(this._fitTimer);
        this._fitTimer = setTimeout(() => this.queryCatalog(false), 150);
      },
      /** 单格可叠多少：装备 / 时装 / 宠物类只能 1 个一格（与后端 DeliverMailItems 同一规则）。 */
      stackOf(row) {
        if (!row) return 1;
        if (row.type === 1 || row.is_avatar || row.type === 5 || row.type === 6 || row.type === 8) return 1;
        return Math.max(1, Number(row.stack_limit || 1));
      },
      /** 右键快速发送的数量：100 只给可叠加的，10000 只给单格能放 1000 以上的（最多 10 格 = 1 封）。 */
      quickQtys(row) {
        const lim = this.stackOf(row);
        const out = [1];
        if (lim > 1) out.push(100);
        if (lim >= 1000) out.push(10000);
        return out;
      },
      onItemCtx(row, event) {
        this.pickedId = row.id;
        this.openCtx(event, "item", row);
      },
      quickPayload(row, num) {
        const keepMsg = (this.sendDlg.mail && this.sendDlg.mail.message) || I.emptyMail().message;
        return {
          mail_type: this.inferMailType(row),
          item_id: Number(row.id) || 0,
          num: num,
          gold: 0,
          enhance: 0,
          forge: 0,
          endurance: 0,
          seal: false,
          top_grade: false,
          increase_type: 0,
          increase_value: 0,
          sender: String(this.sendDlg.sender || "").trim() || "测试发件人",
          message: keepMsg,
        };
      },
      async quickSend(target, num) {
        const row = this.ctx.row;
        this.hideCtx();
        if (!row || this.sending) return;
        const payload = this.quickPayload(row, num);
        const label = (row.name || row.id) + " x" + num;
        if (target === "online") {
          const ok = await U.confirm(label + "  发给全部在线角色", "在线发放", "warning");
          if (!ok) return;
        } else if (!U.requireChar(this.current)) {
          return;
        }
        this.sending = true;
        try {
          if (target === "online") {
            const data = await window.gmApi.call("send_mail_online", payload);
            const n = (data && (data.sent_chars || data.sent)) || 0;
            U.toast("success", label + "  在线 " + n);
            U.log(label + "  发给在线角色 " + n, "success", "邮件");
          } else {
            await window.gmApi.call("send_mail", this.current.cno, payload);
            U.toast("success", label + "  " + (this.current.name || this.current.cno));
            U.log(label + "  发给 " + U.formatChar(this.current), "success", "邮件");
          }
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.sending = false;
        }
      },
      kindName(kind) {
        return I.walletKindLabel[kind] || kind;
      },
      startCatResize(event) {
        U.startSplitDrag({
          event,
          axis: "x",
          min: 110,
          max: 320,
          startSize: this.catW,
          onMove: (v) => { this.catW = v; },
        });
      },
      itemRowClass({ row }) {
        return row ? I.rowClass(row) : "";
      },
      rarityName(r) {
        return I.rarityName(r);
      },
      rarityClass(r) {
        return I.rarityClass(r);
      },
      async loadWallet() {
        if (!this.info.db_connected || !U.hasAccount(this.current)) {
          this.wallet = U.emptyWallet();
          this.walletKey = "";
          return;
        }
        const key = (Number(this.current.uid) || 0) + ":" + (Number(this.current.cno) || 0);
        if (this.walletKey === key) return;
        this.walletKey = key;
        this.walletLoading = true;
        try {
          const data = await window.gmApi.call("get_wallet", this.current.uid, this.current.cno || 0);
          if (this.walletKey !== key) return;
          Object.assign(this.wallet, data || {});
        } catch (err) {
          if (this.walletKey === key) U.toast("error", U.errText(err));
        } finally {
          if (this.walletKey === key) {
            this.walletLoading = false;
            this.walletKey = "";
          }
        }
      },
      actualAmount() {
        const n = Number(this.chargeAmount || 0);
        if (Number.isNaN(n)) return 0;
        return this.chargeUnit === "元" ? n * Number(this.ratio || 1) : n;
      },
      async doCharge() {
        if (!U.requireAccount(this.current)) return;
        const amount = this.actualAmount();
        if (amount <= 0) {
          U.toast("warning", "充值数量要大于 0");
          return;
        }
        const ok = await U.confirm(
          "确认充值 " + amount + " " + this.kindName(this.chargeKind) + " 到当前账号/角色？",
          "充值确认"
        );
        if (!ok) return;
        try {
          const data = await window.gmApi.call(
            "charge_wallet",
            this.current.uid,
            this.current.cno || 0,
            this.chargeKind,
            amount
          );
          Object.assign(this.wallet, data || {});
          U.toast("success", "充值成功");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async doClear() {
        if (!U.requireAccount(this.current)) return;
        const ok = await U.confirm("确认清空当前 " + this.kindName(this.clearKind) + "？", "清空确认", "warning");
        if (!ok) return;
        try {
          const data = await window.gmApi.call(
            "clear_wallet",
            this.current.uid,
            this.current.cno || 0,
            this.clearKind
          );
          Object.assign(this.wallet, data || {});
          U.toast("success", "已清空");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async queryCatalog(resetPage) {
        if (resetPage) this.itemPage = 1;
        this.itemLoading = true;
        try {
          const data = await window.gmApi.call("query_mail_catalog", {
            keyword: String(this.filters.keyword || "").trim(),
            category: this.filters.category || "all",
            min_level: Number(this.filters.min_level || 0) || 0,
            max_level: Number(this.filters.max_level || 0) || 0,
            rarity: Number(this.filters.rarity),
            job: this.filters.job || "",
            page: this.itemPage,
            page_size: this.itemPageSize,
          });
          this.items = (data && data.items) || [];
          if (this._fit) this.$nextTick(() => this._fit.check());
          this.itemTotal = Number((data && data.total) || 0);
          this.itemPage = Number((data && data.page) || 1);
          this.itemPageCount = Math.max(1, Number((data && data.page_count) || 1));
          this.pvfLoaded = !!(data && data.pvf_loaded);
          if (data && Array.isArray(data.categories) && data.categories.length) {
            this.categories = data.categories;
          }
          if (this.items.length) {
            const ids = this.items.map((x) => x.id);
            I.prefetchIcons(ids);
          }
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.itemLoading = false;
        }
      },
      resetFilters() {
        this.filters.keyword = "";
        this.filters.category = "all";
        this.filters.min_level = "";
        this.filters.max_level = "";
        this.filters.rarity = -1;
        this.filters.job = "";
        this.queryCatalog(true);
      },
      selectCategory(key) {
        this.filters.category = key || "all";
        this.queryCatalog(true);
      },
      goPage(p) {
        const next = Math.max(1, Math.min(this.itemPageCount, p));
        if (next === this.itemPage) return;
        this.itemPage = next;
        this.queryCatalog(false);
      },
      changePageSize() {
        this.queryCatalog(true);
      },
      inferMailType(meta) {
        if (!meta) return "普通邮件";
        if (meta.is_avatar || meta.type === 8) return "时装邮件";
        if (meta.type === 5 || (meta.type === 7 && meta.category !== "stackable")) return "宠物邮件";
        return "普通邮件";
      },
      openSendForItem(row) {
        if (!row) return;
        const msgKeep = (this.sendDlg.mail && this.sendDlg.mail.message) || I.emptyMail().message;
        const m = I.emptyMail();
        m.message = msgKeep;
        m.item_id = String(row.id);
        m.item_name = row.name || String(row.id);
        m.num = 1;
        m.type = this.inferMailType(row);
        this.sendDlg.customMode = false;
        this.sendDlg.meta = Object.assign({}, row);
        this.sendDlg.mail = m;
        this.sendDlg.targetMode = this.sendDlg.targetMode || "char";
        this.sendDlg.visible = true;
      },
      openCustomSend() {
        const msgKeep = (this.sendDlg.mail && this.sendDlg.mail.message) || I.emptyMail().message;
        const m = I.emptyMail();
        m.message = msgKeep;
        const kw = String(this.filters.keyword || "").trim();
        if (/^\d+$/.test(kw)) m.item_id = kw;
        this.sendDlg.customMode = true;
        this.sendDlg.meta = null;
        this.sendDlg.mail = m;
        this.sendDlg.visible = true;
        if (m.item_id) this.lookupDlgItem();
      },
      closeSendDlg() {
        this.sendDlg.visible = false;
      },
      resetSendForm() {
        const keepMsg = (this.sendDlg.mail && this.sendDlg.mail.message) || I.emptyMail().message;
        const keepId = this.sendDlg.mail ? this.sendDlg.mail.item_id : "";
        const keepName = this.sendDlg.mail ? this.sendDlg.mail.item_name : "";
        const fresh = I.emptyMail();
        fresh.message = keepMsg;
        if (!this.sendDlg.customMode) {
          fresh.item_id = keepId;
          fresh.item_name = keepName;
          fresh.type = this.inferMailType(this.sendDlg.meta);
        } else {
          this.sendDlg.meta = null;
        }
        this.sendDlg.mail = fresh;
      },
      async lookupDlgItem() {
        const raw = String((this.sendDlg.mail && this.sendDlg.mail.item_id) || "").trim();
        const id = Number(raw || 0);
        if (!raw || Number.isNaN(id) || id <= 0) {
          this.sendDlg.mail.item_name = "";
          this.sendDlg.meta = null;
          return;
        }
        try {
          const data = await window.gmApi.call("get_item_info", id);
          if (data && data.found) {
            this.sendDlg.meta = data;
            this.sendDlg.mail.item_name = data.name || String(id);
            this.sendDlg.mail.type = this.inferMailType(data);
          } else {
            this.sendDlg.meta = null;
            this.sendDlg.mail.item_name = "自定义 ID：" + id + "（PVF 未收录，将按此 ID 原样发信）";
          }
        } catch (err) {
          this.sendDlg.meta = null;
          this.sendDlg.mail.item_name = "";
        }
      },
      buildDlgPayload() {
        const m = this.sendDlg.mail;
        return {
          mail_type: m.type,
          item_id: Number(m.item_id || 0) || 0,
          num: Number(m.num || 0) || 0,
          gold: Number(m.gold || 0) || 0,
          enhance: Number(m.enhance || 0) || 0,
          forge: Number(m.forge || 0) || 0,
          endurance: Number(m.endurance || 0) || 0,
          seal: !!m.seal,
          top_grade: !!m.topGrade,
          increase_type: Number(m.increase_type || 0) || 0,
          increase_value: Number(m.increase_value || 0) || 0,
          sender: String(this.sendDlg.sender || "").trim() || "测试发件人",
          message: m.message || "",
        };
      },
      async confirmSend() {
        if (this.sending) return;
        const payload = this.buildDlgPayload();
        if (this.sendDlg.targetMode === "online") {
          const ok = await U.confirm("将把此邮件发放给全部在线角色，确定？", "确认群发在线", "warning");
          if (!ok) return;
          this.sending = true;
          try {
            const data = await window.gmApi.call("send_mail_online", payload);
            U.toast("success", (data && data.message) || ("已发给 " + ((data && (data.sent_chars || data.sent)) || 0) + " 名在线角色"));
            this.closeSendDlg();
          } catch (err) {
            U.toast("error", U.errText(err));
          } finally {
            this.sending = false;
          }
          return;
        }

        if (!U.requireChar(this.current)) return;
        this.sending = true;
        try {
          const data = await window.gmApi.call("send_mail", this.current.cno, payload);
          U.toast("success", (data && data.message) || ("已发送给 " + U.formatChar(this.current)));
          this.closeSendDlg();
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.sending = false;
        }
      },
    },
    template: `
      <div class="mail-panel">
        <div class="mail-top-strip" v-loading="walletLoading">
          <div class="mail-wallet-pills">
            <span class="mw-pill">点券 <b>{{ wallet.cera }}</b></span>
            <span class="mw-pill">代币 <b>{{ wallet.cera_point }}</b></span>
            <span class="mw-pill">SP <b>{{ wallet.sp }}</b></span>
            <span class="mw-pill">TP <b>{{ wallet.tp }}</b></span>
            <span class="mw-pill">QP <b>{{ wallet.qp }}</b></span>
          </div>
          <div class="mail-strip-actions">
            <button class="btn" :class="{ active: walletOpen }" type="button" @click="walletOpen = !walletOpen">
              充值
            </button>
            <button class="btn" type="button" :disabled="itemLoading" @click="queryCatalog(false)">刷新</button>
          </div>
        </div>

        <div class="mail-wallet-drawer" v-if="walletOpen">
          <div class="charge-ratio">
            比例 1元 = <input class="mini" type="number" min="1" v-model.number="ratio"> 点
          </div>
          <div class="charge-row">
            <input class="mini" type="number" min="0" v-model.number="chargeAmount">
            <select v-model="chargeUnit">
              <option>元</option>
              <option>点</option>
            </select>
            <select v-model="chargeKind">
              <option v-for="k in walletKinds" :key="'c'+k.value" :value="k.value">{{ k.label }}</option>
            </select>
            <button class="btn primary" type="button" @click="doCharge">确认充值</button>
          </div>
          <div class="charge-row">
            <select v-model="clearKind">
              <option v-for="k in walletKinds" :key="'x'+k.value" :value="k.value">{{ k.label }}</option>
            </select>
            <button class="btn danger" type="button" @click="doClear">清空此项</button>
          </div>
        </div>

        <div class="mail-filter-bar">
          <input
            class="mf-kw"
            type="text"
            v-model="filters.keyword"
            placeholder="名称 / 代码"
            @keydown.enter="queryCatalog(true)"
          />
          <label class="mf-lv">
            <input type="number" min="0" max="200" v-model="filters.min_level" placeholder="最低等级" @keydown.enter="queryCatalog(true)">
            <input type="number" min="0" max="200" v-model="filters.max_level" placeholder="最高等级" @keydown.enter="queryCatalog(true)">
          </label>
          <select class="mf-sel" v-model="filters.job" @change="queryCatalog(true)">
            <option value="">全部职业</option>
            <option value="swordman">鬼剑士</option>
            <option value="fighter">格斗家</option>
            <option value="gunner">神枪手</option>
            <option value="mage">魔法师</option>
            <option value="priest">圣职者</option>
            <option value="thief">暗夜使者</option>
          </select>
          <select class="mf-sel" v-model.number="filters.rarity" @change="queryCatalog(true)">
            <option :value="-1">全部品质</option>
            <option v-for="r in rarities" :key="'fr'+r.value" :value="r.value">{{ r.name }}</option>
          </select>
          <button class="btn primary" type="button" :disabled="itemLoading" @click="queryCatalog(true)">搜索</button>
          <button class="btn" type="button" :disabled="itemLoading" @click="resetFilters">重置</button>
          <button class="btn" type="button" @click="openCustomSend">自定义</button>
          <span class="spacer"></span>
          <span class="mf-count">{{ itemTotal }}</span>
        </div>

        <div class="mail-catalog-main">
          <aside class="mail-cat-side" :style="{ flex: '0 0 ' + catW + 'px', width: catW + 'px' }">
            <div v-for="grp in categoryGroups" :key="grp.name" class="mc-group">
              <div class="mc-group-title">{{ grp.name }}</div>
              <button
                v-for="cat in grp.items"
                :key="cat.key"
                type="button"
                class="mc-item"
                :class="{ active: filters.category === cat.key }"
                @click="selectCategory(cat.key)"
              >
                <span class="mc-label">{{ cat.label }}</span>
                <span class="mc-cnt">{{ cat.count }}</span>
              </button>
            </div>
          </aside>
          <div class="pane-split-handle" @mousedown.prevent="startCatResize" @dblclick="catW = 136"></div>

          <section class="mail-cat-content">
            <div class="mail-cat-table mt-wrap" ref="catWrap" :class="{ busy: itemLoading }">
              <table class="mt mt-items">
                <colgroup><col style="width:52px"><col style="width:100px"><col><col style="width:70px"></colgroup>
                <thead><tr><th class="no"></th><th>代码</th><th>名称</th><th></th></tr></thead>
                <tbody>
                  <tr
                    v-for="(row, ri) in items"
                    :key="row.id"
                    :class="{ on: pickedId === row.id }"
                    @click="pickedId = row.id"
                    @dblclick="openSendForItem(row)"
                    @contextmenu.prevent="onItemCtx(row, $event)"
                  >
                    <td class="no">{{ (itemPage - 1) * itemPageSize + ri + 1 }}</td>
                    <td>{{ row.id }}</td>
                    <td class="td-item"><item-icon :id="row.id" :size="20" /><item-name :id="row.id" :name="row.name" :rarity="row.rarity" /></td>
                    <td class="td-act"><button class="tbtn" type="button" @click.stop="openSendForItem(row)">发送</button></td>
                  </tr>
                </tbody>
              </table>
              <div class="mt-empty" v-if="!items.length && !itemLoading">{{ pvfLoaded ? '无' : 'PVF 未加载' }}</div>
            </div>
            <div v-show="ctx.visible" class="acct-ctx" :style="ctxStyle" @click.stop>
              <div class="ctx-label">{{ current && current.cno ? (current.name || current.cno) : '未选角色' }}</div>
              <button
                v-for="n in quickQtys(ctx.row)"
                :key="'qc' + n"
                class="ctx-item"
                type="button"
                :disabled="!(current && current.cno) || sending"
                @click="quickSend('char', n)"
              >发送 {{ n }}</button>
              <div class="ctx-sep"></div>
              <div class="ctx-label">在线角色</div>
              <button
                v-for="n in quickQtys(ctx.row)"
                :key="'qo' + n"
                class="ctx-item"
                type="button"
                :disabled="sending"
                @click="quickSend('online', n)"
              >发送 {{ n }}</button>
              <div class="ctx-sep"></div>
              <button class="ctx-item" type="button" @click="hideCtx(); openSendForItem(ctx.row)">详细发送</button>
            </div>
            <div class="mail-cat-pager">
              <button class="btn" type="button" :disabled="itemPage <= 1 || itemLoading" @click="goPage(itemPage - 1)">上一页</button>
              <span class="mcp-info">{{ itemPage }} / {{ itemPageCount }}</span>
              <button class="btn" type="button" :disabled="itemPage >= itemPageCount || itemLoading" @click="goPage(itemPage + 1)">下一页</button>
            </div>
          </section>
        </div>

        <div class="dlg-mask" v-if="sendDlg.visible" @click.self="closeSendDlg">
          <div class="dlg mail-send-dlg">
            <div class="msd-head">
              <h3>发送邮件</h3>
              <span class="msd-head-target" :class="{ online: sendDlg.targetMode === 'online', empty: sendDlg.targetMode !== 'online' && !(current && current.cno) }">
                {{ sendDlg.targetMode === 'online' ? '在线角色' : dlgCharOptionLabel }}
              </span>
              <span class="spacer"></span>
              <button class="btn msd-close" type="button" @click="closeSendDlg">×</button>
            </div>

            <div class="msd-hero">
              <item-icon :id="dlgItemIdNum" :size="36" />
              <div class="msd-hero-info">
                <div class="msd-item-title">
                  <item-name v-if="sendDlg.meta && sendDlg.meta.found !== false" :id="dlgItemIdNum" :name="sendDlg.mail.item_name" :rarity="sendDlg.meta.rarity || 0" />
                  <span v-else class="msd-item-custom">{{ sendDlg.mail.item_name || (dlgItemIdNum > 0 ? dlgItemIdNum : '') }}</span>
                </div>
                <div class="msd-item-meta">
                  <span>{{ (sendDlg.meta && sendDlg.meta.type_zh) || '道具' }}</span>
                  <span v-if="sendDlg.meta && sendDlg.meta.min_level > 0">Lv {{ sendDlg.meta.min_level }}</span>
                  <span>叠加 {{ dlgStackLimit }}</span>
                </div>
              </div>
              <div class="msd-code-edit">
                <span class="msd-code-lbl">代码</span>
                <input type="text" v-model="sendDlg.mail.item_id" @keydown.enter="lookupDlgItem" @blur="lookupDlgItem">
              </div>
            </div>

            <div class="msd-body">
              <div class="msd-row">
                <label class="msd-field">
                  <span>收件</span>
                  <select v-model="sendDlg.targetMode">
                    <option value="char">{{ dlgCharOptionLabel }}</option>
                    <option value="online">全部在线角色</option>
                  </select>
                </label>
                <label class="msd-field">
                  <span>类型</span>
                  <select v-model="sendDlg.mail.type">
                    <option v-for="t in mailTypes" :key="t" :value="t">{{ t }}</option>
                  </select>
                </label>
                <label class="msd-field">
                  <span>金币</span>
                  <input type="number" min="0" v-model.number="sendDlg.mail.gold">
                </label>
              </div>

              <div class="msd-qty-row">
                <label class="msd-field msd-qty-input">
                  <span>数量</span>
                  <input type="number" min="0" v-model.number="sendDlg.mail.num">
                </label>
                <div class="msd-chips">
                  <button
                    v-for="q in dlgQuickQtys"
                    :key="'q'+q"
                    type="button"
                    class="btn btn-sm"
                    @click="sendDlg.mail.num = q"
                  >{{ q }}</button>
                </div>
              </div>

              <div class="msd-row three">
                <label class="msd-field">
                  <span>强化</span>
                  <select v-model="sendDlg.mail.enhance">
                    <option v-for="n in enhanceOptions" :key="'se'+n" :value="n">+{{ n }}</option>
                  </select>
                </label>
                <label class="msd-field">
                  <span>增幅</span>
                  <select v-model="sendDlg.mail.increase_type">
                    <option v-for="r in redTypes" :key="'sr'+r.value" :value="r.value">{{ r.label }}</option>
                  </select>
                </label>
                <label class="msd-field">
                  <span>数值</span>
                  <input type="number" min="0" v-model.number="sendDlg.mail.increase_value">
                </label>
              </div>

              <div class="msd-row three">
                <label class="msd-field">
                  <span>锻造</span>
                  <select v-model="sendDlg.mail.forge">
                    <option v-for="n in forgeOptions" :key="'sf'+n" :value="n">+{{ n }}</option>
                  </select>
                </label>
                <label class="msd-field">
                  <span>耐久</span>
                  <input type="number" min="0" v-model.number="sendDlg.mail.endurance">
                </label>
                <div class="msd-field msd-flags">
                  <span>标记</span>
                  <div class="msd-checks">
                    <label class="mail-check"><input type="checkbox" v-model="sendDlg.mail.seal"> 封装</label>
                    <label class="mail-check"><input type="checkbox" v-model="sendDlg.mail.topGrade"> 最上级</label>
                  </div>
                </div>
              </div>

              <div class="msd-row">
                <label class="msd-field">
                  <span>发件人</span>
                  <input type="text" v-model="sendDlg.sender" placeholder="测试发件人">
                </label>
              </div>

              <label class="mail-message msd-msg">
                <span>内容</span>
                <textarea v-model="sendDlg.mail.message"></textarea>
              </label>
            </div>

            <div class="dlg-actions msd-foot">
              <button class="btn" type="button" @click="resetSendForm">重置</button>
              <button class="btn" type="button" @click="closeSendDlg">取消</button>
              <button class="btn primary" type="button" :disabled="sending" @click="confirmSend">
                {{ sending ? '发送中' : '发送' }}
              </button>
            </div>
          </div>
        </div>
      </div>
    `,
  };

  const BackpackPanel = {
    name: "backpack-panel",
    mixins: [window.GmUI.ctxMixin],
    props: ["info", "current", "focus", "active"],
    emits: ["focus-done"],
    data() {
      return {
        loading: false,
        saving: false,
        tab: "all",
        showEmpty: true,
        focusedKey: "",
        page: 1,
        pageSize: 30,
        tabs: [
          { id: "all", title: "全部" },
          { id: "quick", title: "快捷栏" },
          { id: "equip", title: "装备" },
          { id: "consume", title: "消耗品" },
          { id: "material", title: "材料" },
          { id: "expert", title: "副职业" },
          { id: "quest", title: "任务材料" },
          { id: "wear", title: "穿戴栏" },
          { id: "pet-eq", title: "宠物装备" },
          { id: "pet", title: "宠物" },
          { id: "avatar", title: "时装" },
          { id: "mail", title: "邮件" },
          { id: "cargo", title: "仓库" },
          { id: "safe", title: "账号金库" },
        ],
        items: [],
        // 服务端规则（ServerItemRules）检出的、没法落到某一行上的问题：整栏 blob 损坏 / 栏位容量非法等
        issues: [],
        rulesReady: true,
        onlyBad: false,
        money: 0,
        moneyDraft: 0,
        keyword: "",
        picked: [],
        selected: null,
        dirty: {},
        deletes: {},
        editor: { open: false, x: 0, y: 0 },
        anchorKey: "",
        enhanceLevels: I.enhanceLevels,
        forgeLevels: I.forgeLevels,
        redTypes: I.redTypes,
        // 原「物品高级编辑」并进来：宝珠 / 异界 / 魔法封印 / 61 字节，折叠区
        advOpen: (function () { try { return localStorage.getItem("gm.bp.advOpen") !== "0"; } catch (_e) { return true; } })(),
        hexText: "",
        sealOpts: [[], [], [], []],
        sealDictLoaded: true,
      };
    },
    computed: {
      filtered() {
        const tab = this.tab;
        const key = this.keyword.trim().toLowerCase();
        return this.items.filter((row) => {
          const groups = row.groups || [];
          // 「全部」也只收带 all 组的行：空槽位不进全部（与原工具一致）
          if (groups.indexOf(tab) < 0) return false;
          if (this.onlyBad && !row.err_level) return false;
          if (!key) return true;
          return [row.item_name, row.item_id, row.type_zh, row.sender, row.nickname]
            .join(" ")
            .toLowerCase()
            .indexOf(key) >= 0;
        });
      },
      bpPageCount() {
        return Math.max(1, Math.ceil(this.filtered.length / this.pageSize) || 1);
      },
      pagedFiltered() {
        const list = this.filtered;
        if (list.length <= this.pageSize) return list;
        const p = Math.min(this.page, this.bpPageCount);
        const start = (p - 1) * this.pageSize;
        return list.slice(start, start + this.pageSize);
      },
      dirtyCount() {
        return Object.keys(this.dirty).length;
      },
      /** 行上的问题计数（红 = 服务端会踢线，黄 = 异常但不踢）。不受当前子栏筛选影响。 */
      badCount() {
        let error = 0;
        let warn = 0;
        this.items.forEach((row) => {
          if (row.err_level === "error") error++;
          else if (row.err_level === "warn") warn++;
        });
        this.issues.forEach((it) => {
          if (it.err_level === "error") error++;
          else warn++;
        });
        return { error, warn };
      },
      tabReadonly() {
        return this.tab === "pet" || this.tab === "avatar" || this.tab === "mail";
      },
      pickedSet() {
        const m = {};
        this.picked.forEach((r) => { m[r.key] = true; });
        return m;
      },
      canEdit() {
        return this.selected && !this.selected.readonly && !this.deletes[this.selected.key];
      },
      /** 只有存在背包 blob 里的格子才有宝珠 / 封印这些字节（时装、宠物、邮件没有）。 */
      canAdv() {
        return !!(this.canEdit && this.selected.kind === "blob");
      },
    },
    watch: {
      "current.cno"() {
        if (this.active === false) {
          this._needsReload = true;
          return;
        }
        this.load();
      },
      active(val) {
        if (val && this._needsReload) {
          this._needsReload = false;
          this.load();
        }
      },
      tab() {
        this.page = 1;
      },
      keyword() {
        this.page = 1;
      },
      // immediate：从全服搜索「打开」进来时 focus 在建实例时就带上了。
      // 此时 mounted 里的 load() 还没跑，applyFocus 自己会等 loading 结束。
      focus: {
        immediate: true,
        handler(val) {
          if (val) this.applyFocus(val);
          else this.focusedKey = "";
        },
      },
    },
    created() {
      this.sealTimers = {};
    },
    mounted() {
      const wrap = this.$refs.bpWrap;
      if (wrap) {
        this._fit = U.watchFitRows(wrap, (n) => this.onFitRows(n));
        this._unwheel = U.wheelPager(wrap, (d) => this.stepPage(d));
      }
      this.load();
      this.checkSealDict();
    },
    beforeUnmount() {
      if (this._fit) this._fit.stop();
      if (this._unwheel) this._unwheel();
      Object.keys(this.sealTimers || {}).forEach((k) => clearTimeout(this.sealTimers[k]));
    },
    methods: {
      /** 窗口高度变了：每页行数跟着变，尽量保持当前页第一行还在眼前。 */
      onFitRows(n) {
        const start = (this.page - 1) * this.pageSize;
        this.pageSize = n;
        this.page = Math.floor(start / n) + 1;
      },
      stepPage(d) {
        const next = Math.max(1, Math.min(this.bpPageCount, this.page + d));
        if (next !== this.page) this.page = next;
      },
      rowClass({ row }) {
        if (!row) return "";
        // 与原工具规则一致：服务端校验不过（会断线）整行红色，异常但不踢的黄色
        const bad = row.err_level === "error" ? "crash-row" : row.err_level === "warn" ? "soft-row" : "";
        let own = "";
        if (this.focusedKey && row.key === this.focusedKey) own = "row-focus";
        else if (this.deletes[row.key]) own = "row-delete";
        else if (this.dirty[row.key]) own = "row-dirty";
        else if (row.empty) own = "row-empty";
        return bad && own ? own + " " + bad : (own || bad);
      },
      /**
       * 定位到某一格：切子栏 + 选中 + 高亮一会儿。
       * 定位通常比 load() 先到（focus 是 immediate watcher，背包数据要等 unpack_inventory），
       * 而 load() 结束时会清空 selected —— 所以这里只登记「要选哪一格」，
       * 真正的选中交给 load() 里的 selectRowByKey，避免两边抢时序。
       */
      async applyFocus(focus) {
        if (!focus) return;
        if (focus.tab) this.tab = focus.tab;
        if (!focus.key) {
          this.$emit("focus-done");
          return;
        }
        this._pendingKey = focus.key;
        // 数据已经在了（比如切回来 keep-alive），就不用等 load
        if (this.items.some((item) => item.key === focus.key)) {
          this._pendingKey = "";
          this.selectRowByKey(focus.key);
        }
        this.$emit("focus-done");
      },
      async load() {
        const keepKey = this._pendingKey || "";
        this.hideCtx();
        this.editor.open = false;
        this.picked = [];
        this.selected = null;
        this.anchorKey = "";
        this.dirty = {};
        this.deletes = {};
        if (!this.info.db_connected || !U.hasChar(this.current)) {
          this.items = [];
          this.money = 0;
          this.moneyDraft = 0;
          this._pendingKey = "";
          return;
        }
        this.loading = true;
        try {
          const data = await window.gmApi.call("unpack_inventory", this.current.cno, this.showEmpty);
          this.items = (data && data.items) || [];
          this.issues = (data && data.issues) || [];
          this.rulesReady = !data || data.rules_ready !== false;
          this.money = (data && data.money) || 0;
          this.moneyDraft = this.money;
          // 从全服搜索「打开」进来的定位：数据到位后直接把那一格选上
          if (keepKey) this.selectRowByKey(keepKey);
        } catch (err) {
          this.items = [];
          this.issues = [];
          U.toast("error", U.errText(err));
        } finally {
          this.loading = false;
          this._pendingKey = "";

        }
      },
      /** 按 key 选中一行并一直高亮（背包里没有这一格就只在日志里说一声）。 */
      selectRowByKey(key) {
        const row = this.items.find((item) => item.key === key);
        if (!row) {
          U.log("这个角色背包里没有 " + key, "warn", "账号");
          return null;
        }
        const idx = this.filtered.indexOf(row);
        if (idx >= 0) {
          this.page = Math.floor(idx / this.pageSize) + 1;
        }
        this.focusedKey = row.key;
        this.picked = [row];
        this.anchorKey = row.key;
        this.onSelect(row);
        return row;
      },
      onSelect(row) {
        this.selected = row;
        if (row && row.empty && !row.item_id) row.item_id = "";
        this.sealOpts = [[], [], [], []];
        this.hexText = row ? String(row.bytes_hex || "") : "";
        if (row && row.kind === "blob") this.ensureAdv(row);
        // 启动时背包比 PVF 先挂载，那次检查可能是「未加载」，选格子时再确认一次
        if (!this.sealDictLoaded) this.checkSealDict();
      },
      /** 给格子补齐高级字段（宝珠 / 异界 / 4 条封印），编辑时直接改在行上，和基础字段一起进「保存修改」。 */
      ensureAdv(row) {
        if (row._advReady) return;
        const seals = Array.isArray(row.seals) ? row.seals : [];
        row.seals = [0, 1, 2, 3].map((i) => {
          const s = seals[i] || {};
          return { id: Number(s.id || 0), name: s.name || "", value: Number(s.value || 0) };
        });
        row.orb = Number(row.orb || 0);
        row.orb_name = row.orb_name || "";
        row.otherworld = String(row.otherworld || "0000");
        row.cover_magic = Number(row.cover_magic || 0);
        row.forth = row.cover_magic % 4 === 3;
        row._advReady = true;
      },
      markAdv() {
        if (!this.selected) return;
        this.selected._adv = true;
        this.markDirty();
      },
      toggleAdv() {
        this.advOpen = !this.advOpen;
        try { localStorage.setItem("gm.bp.advOpen", this.advOpen ? "1" : "0"); } catch (_e) { /* ignore */ }
      },
      async lookupOrb() {
        const row = this.selected;
        if (!row) return;
        const id = Number(row.orb || 0);
        if (!id) {
          row.orb_name = "";
        } else {
          try {
            const data = await window.gmApi.call("get_item_info", id);
            row.orb_name = data && data.found ? data.name : "未知代码 " + id;
          } catch (_err) {
            row.orb_name = "";
          }
        }
        this.markAdv();
      },
      async checkSealDict() {
        try {
          const data = await window.gmApi.call("search_magic_seals", "", 1);
          this.sealDictLoaded = !data || data.loaded !== false;
        } catch (_err) {
          this.sealDictLoaded = false;
        }
      },
      async searchSeals(i) {
        const row = this.selected;
        if (!row || !row.seals) return;
        const kw = String(row.seals[i].name || "").trim();
        if (!kw) {
          this.sealOpts[i] = [];
          return;
        }
        try {
          const data = await window.gmApi.call("search_magic_seals", kw, 60);
          if (data) this.sealDictLoaded = data.loaded !== false;
          this.sealOpts[i] = (data && data.items) || [];
        } catch (_err) {
          this.sealOpts[i] = [];
        }
      },
      onSealNameInput(i) {
        clearTimeout(this.sealTimers[i]);
        this.sealTimers[i] = setTimeout(() => this.searchSeals(i), 300);
      },
      onSealNamePick(i) {
        const row = this.selected;
        if (!row || !row.seals) return;
        const s = row.seals[i];
        const name = String(s.name || "").trim();
        const hit = (this.sealOpts[i] || []).find((o) => o.name === name);
        if (hit) s.id = Number(hit.id);
        this.markAdv();
      },
      async onSealIdChange(i) {
        const row = this.selected;
        if (!row || !row.seals) return;
        const s = row.seals[i];
        const id = Number(s.id || 0);
        this.markAdv();
        if (!id) {
          s.id = 0;
          s.name = "";
          return;
        }
        try {
          const data = await window.gmApi.call("search_magic_seals", String(id), 60);
          if (data) this.sealDictLoaded = data.loaded !== false;
          const items = (data && data.items) || [];
          const hit = items.find((o) => Number(o.id) === id);
          if (hit) {
            s.name = hit.name;
            this.sealOpts[i] = items;
          }
        } catch (_err) {
          /* 词典不可用时不打断输入 */
        }
      },
      otherworldHex(row) {
        return String((row && row.otherworld) || "").toLowerCase().replace(/[^0-9a-f]/g, "");
      },
      /** 按当前表单生成 61 字节（未在表单里的字节从原始 bytes_hex 保留）。 */
      generateBytes() {
        const row = this.selected;
        if (!row || row.kind !== "blob") return;
        const ow = this.otherworldHex(row);
        if (ow.length !== 4) {
          U.toast("error", "异界必须是 4 位十六进制（2 字节）");
          return;
        }
        const orig = String(row.bytes_hex || "").toLowerCase().replace(/[^0-9a-f]/g, "");
        const keepOk = orig.length === 122;
        const keep = (start, len) => (keepOk ? orig.substr(start * 2, len * 2) : "00".repeat(len));
        const b6hi = keepOk ? parseInt(orig.substr(12, 2), 16) & 0xe0 : 0;
        const out = [];
        const byte = (v) => out.push((Number(v) & 0xff).toString(16).padStart(2, "0"));
        const u16le = (v) => { const n = Number(v) & 0xffff; byte(n & 0xff); byte(n >> 8); };
        const u32le = (v) => { const n = Number(v) >>> 0; for (let i = 0; i < 4; i += 1) byte((n >>> (i * 8)) & 0xff); };
        const u32be = (v) => { const n = Number(v) >>> 0; for (let i = 3; i >= 0; i -= 1) byte((n >>> (i * 8)) & 0xff); };
        const raw = (hex) => { for (let i = 0; i < hex.length; i += 2) out.push(hex.substr(i, 2)); };
        const type = Number(row.type || 0) & 0xff;
        const num = Number(row.num || 0);
        byte(row.seal ? 1 : 0);
        byte(type);
        u32le(Number(row.item_id || 0));
        byte((Number(row.enhance || 0) & 31) | b6hi);
        if (type === 1) u32be(num); else u32le(num);
        u16le(row.durability);
        u32le(row.orb);
        byte(row.increase_type);
        u16le(row.increase_value);
        raw(keep(20, 11));
        raw(ow);
        raw(keep(33, 4));
        const pushSeal = (i) => {
          const s = (row.seals || [])[i] || { id: 0, value: 0 };
          const id = Number(s.id || 0) & 0xff;
          if (!id) { raw("000000"); return; }
          byte(id);
          const v = Number(s.value || 0) & 0xffff;
          byte(v >> 8);
          byte(v & 0xff);
        };
        pushSeal(0);
        pushSeal(1);
        pushSeal(2);
        raw(keep(46, 1));
        pushSeal(3);
        let cover = Number(row.cover_magic || 0) & 0xff;
        if (row.forth) cover = 3;
        else if (cover % 4 === 3) cover = 0;
        byte(cover);
        byte(row.forge);
        raw(keep(52, 9));
        this.hexText = out.join("");
        U.toast("success", "已按表单生成 61 字节");
      },
      /** 把 Hex 拆回表单字段（只改表单，保存时仍按字段写入）。 */
      importBytes() {
        const row = this.selected;
        if (!row || !this.canAdv) return;
        const clean = String(this.hexText || "").toLowerCase().replace(/[^0-9a-f]/g, "");
        if (clean.length !== 122) {
          U.toast("error", "物品字节必须正好 61 字节（122 个十六进制字符），当前有效字符 " + clean.length + " 个");
          return;
        }
        const at = (i) => parseInt(clean.substr(i * 2, 2), 16);
        const u16le = (i) => at(i) | (at(i + 1) << 8);
        const u32le = (i) => (at(i) | (at(i + 1) << 8) | (at(i + 2) << 16) | (at(i + 3) << 24)) >>> 0;
        const u32be = (i) => (((at(i) << 24) | (at(i + 1) << 16) | (at(i + 2) << 8) | at(i + 3)) >>> 0);
        row.seal = at(0) !== 0;
        row.type = at(1);
        row.item_id = u32le(2);
        row.enhance = at(6) & 31;
        row.num = row.type === 1 ? u32be(7) : u32le(7);
        row.durability = u16le(11);
        row.orb = u32le(13);
        row.increase_type = at(17);
        row.increase_value = u16le(18);
        row.otherworld = clean.substr(62, 4);
        const readSeal = (off) => ({ id: at(off), value: (at(off + 1) << 8) | at(off + 2) });
        [readSeal(37), readSeal(40), readSeal(43), readSeal(47)].forEach((ns, i) => {
          const old = row.seals[i] || { id: 0, name: "", value: 0 };
          row.seals[i] = { id: ns.id, value: ns.value, name: old.id === ns.id ? old.name : "" };
        });
        row.cover_magic = at(50);
        row.forth = row.cover_magic % 4 === 3;
        row.forge = at(51);
        this.lookupId();
        if (row.orb > 0) this.lookupOrb(); else row.orb_name = "";
        this.markAdv();
        U.toast("success", "字节已导入表单，点「保存修改」写入");
      },
      async copyBytes() {
        if (!this.hexText) {
          U.toast("warning", "没有可复制的字节");
          return;
        }
        try {
          await U.copyText(this.hexText);
          U.toast("success", "字节已复制");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      markDirty() {
        if (!this.selected) return;
        this.dirty = Object.assign({}, this.dirty, { [this.selected.key]: true });
      },
      async lookupId() {
        if (!this.selected) return;
        const id = Number(this.selected.item_id || 0);
        if (!id) {
          this.selected.item_name = "";
          return;
        }
        try {
          const data = await window.gmApi.call("get_item_info", id);
          this.selected.item_name = data && data.found ? data.name : "未知代码 " + id;
          if (data && data.type) this.selected.type = data.type;
          if (data && data.type_zh) this.selected.type_zh = data.type_zh;
        } catch (err) {
          this.selected.item_name = "";
        }
        this.markDirty();
      },
      /** 单击选中；Ctrl 追加 / 取消；Shift 连选。 */
      onRowClick(row, event) {
        if (!row) return;
        this.hideCtx();
        const list = this.pagedFiltered;
        if (event && event.shiftKey && this.anchorKey) {
          const i0 = list.findIndex((r) => r.key === this.anchorKey);
          const i1 = list.indexOf(row);
          if (i0 >= 0 && i1 >= 0) {
            const lo = Math.min(i0, i1);
            const hi = Math.max(i0, i1);
            this.picked = list.slice(lo, hi + 1);
          }
        } else if (event && (event.ctrlKey || event.metaKey)) {
          const has = this.pickedSet[row.key];
          this.picked = has ? this.picked.filter((r) => r.key !== row.key) : this.picked.concat([row]);
          this.anchorKey = row.key;
        } else {
          this.picked = [row];
          this.anchorKey = row.key;
        }
        if (this.selected !== row) this.onSelect(row);
      },
      onItemCtx(row, event) {
        if (!this.pickedSet[row.key]) {
          this.picked = [row];
          this.anchorKey = row.key;
        }
        if (this.selected !== row) this.onSelect(row);
        this.openCtx(event, "item", row);
      },
      openEditor(row, event) {
        if (row && this.selected !== row) {
          this.picked = [row];
          this.anchorKey = row.key;
          this.onSelect(row);
        }
        if (!this.selected) return;
        this.hideCtx();
        const w = 340;
        const h = Math.min(window.innerHeight - 16, this.selected.kind === "blob" && this.advOpen ? 640 : 380);
        const px = event ? event.clientX + 12 : (window.innerWidth - w) / 2;
        const py = event ? event.clientY - 40 : 80;
        this.editor.x = Math.max(8, Math.min(px, window.innerWidth - w - 8));
        this.editor.y = Math.max(8, Math.min(py, window.innerHeight - h - 8));
        this.editor.open = true;
      },
      closeEditor() {
        this.editor.open = false;
      },
      startEditorDrag(event) {
        if (event.button !== 0) return;
        const sx = event.clientX;
        const sy = event.clientY;
        const ox = this.editor.x;
        const oy = this.editor.y;
        const move = (e) => {
          this.editor.x = Math.max(0, Math.min(window.innerWidth - 120, ox + e.clientX - sx));
          this.editor.y = Math.max(0, Math.min(window.innerHeight - 40, oy + e.clientY - sy));
        };
        const up = () => {
          document.removeEventListener("mousemove", move);
          document.removeEventListener("mouseup", up);
        };
        document.addEventListener("mousemove", move);
        document.addEventListener("mouseup", up);
      },
      rowCls(row) {
        let c = this.rowClass({ row });
        if (this.pickedSet[row.key]) c += " on";
        return c;
      },
      markDelete(rows) {
        const list = rows && rows.length ? rows : this.picked;
        if (!list.length) {
          U.toast("warning", "请先勾选或右键选中物品");
          return;
        }
        const nextDirty = Object.assign({}, this.dirty);
        const nextDel = Object.assign({}, this.deletes);
        list.forEach((row) => {
          nextDirty[row.key] = true;
          nextDel[row.key] = true;
        });
        this.dirty = nextDirty;
        this.deletes = nextDel;
        this.hideCtx();
      },
      undoDelete() {
        if (!this.selected) return;
        const next = Object.assign({}, this.deletes);
        delete next[this.selected.key];
        this.deletes = next;
      },
      async copyItem(field) {
        const row = this.selected;
        if (!row) return;
        const text = field === "id" ? String(row.item_id || "") : String(row.item_name || "");
        try {
          await U.copyText(text);
          U.toast("success", "已复制");
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.hideCtx();
        }
      },
      collectEdits() {
        return Object.keys(this.dirty).map((key) => {
          const row = this.items.find((item) => item.key === key) || {};
          const edit = {
            kind: row.kind,
            blob_key: row.blob_key,
            slot: row.slot,
            ui_id: row.ui_id,
            delete: !!this.deletes[key],
            item_id: Number(row.item_id || 0),
            num: Number(row.num || 0),
            num_grade: Number(row.num || row.num_grade || 0),
            enhance: Number(row.enhance || 0),
            forge: Number(row.forge || 0),
            seal: !!row.seal,
            durability: Number(row.durability || 0),
            increase_type: Number(row.increase_type || 0),
            increase_value: Number(row.increase_value || 0),
            type: Number(row.type || 0),
          };
          // 动过高级字段的格子才带上宝珠 / 异界 / 封印，其余格子后端保留原字节
          if (row._adv && !edit.delete) {
            edit.orb = Number(row.orb || 0);
            edit.otherworld = this.otherworldHex(row);
            edit.seals = (row.seals || []).map((s) => ({ id: Number(s.id || 0), value: Number(s.value || 0) }));
            edit.cover_magic = Number(row.cover_magic || 0);
            edit.forth_seal = !!row.forth;
          }
          return edit;
        });
      },
      async save() {
        if (!U.requireChar(this.current)) return;
        if (!this.dirtyCount) {
          U.toast("warning", "没有待保存的修改");
          return;
        }
        const ok = await U.confirm(
          "确认把 " + this.dirtyCount + " 处背包修改写入数据库？请确认角色不在线。",
          "保存背包"
        );
        if (!ok) return;
        this.saving = true;
        try {
          const data = await window.gmApi.call("commit_items", this.current.cno, this.collectEdits());
          U.toast("success", "已保存 " + ((data && data.changed) || 0) + " 项");
          await this.load();
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.saving = false;
        }
      },
      async addItem() {
        if (!U.requireChar(this.current)) return;
        if (this.tabReadonly) {
          U.toast("warning", "时装 / 宠物 / 邮件请用发送邮件添加");
          return;
        }
        const source = this.selected && !this.selected.readonly ? this.selected : null;
        const itemId = Number((source && source.item_id) || 0);
        if (!itemId) {
          U.toast("warning", "请先在右侧填物品代码，或点一行再改代码");
          return;
        }
        const ok = await U.confirm("在「" + (this.tabs.find((t) => t.id === this.tab) || {}).title + "」空槽写入代码 " + itemId + "？", "添加物品");
        if (!ok) return;
        this.saving = true;
        try {
          const data = await window.gmApi.call("add_inventory_item", this.current.cno, {
            tab: this.tab === "all" ? "consume" : this.tab,
            item_id: itemId,
            num: Number((source && source.num) || 1),
            enhance: Number((source && source.enhance) || 0),
            forge: Number((source && source.forge) || 0),
            seal: !!(source && source.seal),
            durability: Number((source && source.durability) || 0),
            increase_type: Number((source && source.increase_type) || 0),
            increase_value: Number((source && source.increase_value) || 0),
            type: Number((source && source.type) || 0),
          });
          U.toast("success", "已添加到栏位 " + ((data && data.slot) || ""));
          await this.load();
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.saving = false;
        }
      },
      async saveMoney() {
        if (!U.requireChar(this.current)) return;
        try {
          const data = await window.gmApi.call("set_inventory_money", this.current.cno, this.moneyDraft);
          this.money = (data && data.money) || 0;
          this.moneyDraft = this.money;
          U.toast("success", "金币已保存");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
    },
    template: `
      <div class="bp-panel" :class="{ busy: loading }">
        <div class="bp-bar">
          <button class="btn primary" type="button" :disabled="saving || !dirtyCount" @click="save">保存<template v-if="dirtyCount"> {{ dirtyCount }}</template></button>
          <button class="btn" type="button" :disabled="loading || saving" @click="load">刷新</button>
          <button class="btn" type="button" :disabled="saving || tabReadonly" @click="addItem">添加</button>
          <button class="btn" type="button" :disabled="!picked.length" @click="markDelete(picked)">删除</button>
          <input class="bp-filter" type="text" v-model="keyword" placeholder="筛选">
          <label class="check"><input type="checkbox" v-model="showEmpty" @change="load">空槽</label>
          <label class="check" v-if="badCount.error || badCount.warn"><input type="checkbox" v-model="onlyBad">问题</label>
          <span class="spacer"></span>
          <span class="bp-stat bad" v-if="badCount.error">错误 {{ badCount.error }}</span>
          <span class="bp-stat warn" v-if="badCount.warn">异常 {{ badCount.warn }}</span>
          <span class="bp-stat" v-if="!rulesReady">未校验</span>
          <span class="bp-stat">{{ filtered.length }}</span>
        </div>
        <div class="bp-rule-issues" v-if="issues.length">
          <div class="bp-rule-issue" v-for="(it, i) in issues" :key="'iss' + i" :class="it.err_level === 'error' ? 'err' : 'warn'">
            <b>{{ it.tab || it.blob_key }}</b><span v-if="it.slot >= 0">{{ it.slot }}</span><span>{{ it.reason }}</span>
          </div>
        </div>
        <div class="bp-subtabs">
          <button
            v-for="t in tabs"
            :key="t.id"
            class="bp-subtab"
            :class="{ active: tab === t.id }"
            type="button"
            @click="tab = t.id"
          >{{ t.title }}</button>
        </div>
        <div class="bp-main">
          <div class="bp-table mt-wrap" ref="bpWrap">
            <table class="mt mt-items">
              <colgroup>
                <col style="width:40px"><col style="width:76px"><col style="width:50px"><col style="width:70px"><col><col style="width:92px"><col style="width:64px"><col style="width:48px"><col style="width:48px"><col style="width:52px">
              </colgroup>
              <thead><tr><th class="no"></th><th>栏</th><th>栏位</th><th>类型</th><th>物品</th><th>代码</th><th>数量</th><th>强化</th><th>锻造</th><th>校验</th></tr></thead>
              <tbody>
                <tr
                  v-for="(row, ri) in pagedFiltered"
                  :key="row.key"
                  :class="rowCls(row)"
                  @click="onRowClick(row, $event)"
                  @dblclick="openEditor(row, $event)"
                  @contextmenu.prevent="onItemCtx(row, $event)"
                >
                  <td class="no">{{ (page - 1) * pageSize + ri + 1 }}</td>
                  <td>{{ row.tab }}</td>
                  <td>{{ row.slot }}</td>
                  <td :title="row.type_zh">{{ row.type_zh }}</td>
                  <td class="td-item">
                    <template v-if="!row.empty">
                      <item-icon :id="row.item_id" :size="20" />
                      <item-name :id="row.item_id" :name="row.item_name" :rarity="row.rarity" />
                    </template>
                  </td>
                  <td>{{ row.empty ? "" : row.item_id }}</td>
                  <td>{{ row.empty ? "" : row.num }}</td>
                  <td>{{ row.empty || !row.enhance ? "" : row.enhance }}</td>
                  <td>{{ row.empty || !row.forge ? "" : row.forge }}</td>
                  <td><span v-if="row.err_level" class="bp-err-tag" :class="row.err_level" :title="row.err_text">{{ row.err_level === 'error' ? '错误' : '异常' }}</span></td>
                </tr>
              </tbody>
            </table>
            <div class="mt-empty" v-if="!pagedFiltered.length && !loading">无</div>
          </div>
        </div>
        <div class="bp-foot">
          <span class="bp-foot-lb">金币</span>
          <input type="number" min="0" v-model.number="moneyDraft">
          <button class="btn" type="button" :disabled="moneyDraft === money" @click="saveMoney">保存</button>
          <span class="spacer"></span>
          <template v-if="filtered.length > pageSize">
            <button class="tbtn" type="button" :disabled="page <= 1" @click="stepPage(-1)">上一页</button>
            <span class="bp-stat">{{ page }} / {{ bpPageCount }}</span>
            <button class="tbtn" type="button" :disabled="page >= bpPageCount" @click="stepPage(1)">下一页</button>
          </template>
        </div>

        <div v-show="ctx.visible" class="acct-ctx" :style="ctxStyle" @click.stop>
          <button class="ctx-item" type="button" :disabled="!selected || !!selected.empty && !!selected.readonly" @click="openEditor(null, { clientX: ctx.x, clientY: ctx.y })">编辑</button>
          <button class="ctx-item" type="button" v-if="selected && deletes[selected.key]" @click="undoDelete(); hideCtx()">撤销删除</button>
          <button class="ctx-item danger" type="button" v-else @click="markDelete(picked)">删除<template v-if="picked.length > 1"> {{ picked.length }}</template></button>
          <div class="ctx-sep"></div>
          <button class="ctx-item" type="button" :disabled="!!(selected && selected.empty)" @click="copyItem('id')">复制代码</button>
          <button class="ctx-item" type="button" :disabled="!!(selected && selected.empty)" @click="copyItem('name')">复制名称</button>
        </div>

        <div class="fw" v-if="editor.open && selected" :style="{ left: editor.x + 'px', top: editor.y + 'px' }" @click.stop @contextmenu.stop>
          <div class="fw-head" @mousedown.prevent="startEditorDrag">
            <span class="fw-title">{{ selected.tab }} {{ selected.slot || selected.ui_id }}</span>
            <span class="fw-tag" v-if="dirty[selected.key]">已改</span>
            <span class="spacer"></span>
            <button class="fw-x" type="button" @mousedown.stop @click="closeEditor">&times;</button>
          </div>
          <div class="fw-body">
            <div class="fw-err" v-if="selected.err_level" :class="selected.err_level">{{ selected.err_text }}</div>
            <div class="fw-item">
              <item-icon :id="selected.item_id" :size="28" />
              <item-name :id="selected.item_id" :name="selected.item_name" :rarity="selected.rarity" />
            </div>
            <div class="fg">
              <label>代码</label>
              <input type="text" :disabled="!canEdit" v-model="selected.item_id" @blur="lookupId">
            </div>
            <div class="fg">
              <label>数量</label>
              <input type="number" min="0" :disabled="!canEdit" v-model.number="selected.num" @change="markDirty">
            </div>
            <div class="fg2">
              <div class="fg">
                <label>强化</label>
                <select :disabled="!canEdit" v-model="selected.enhance" @change="markDirty">
                  <option v-for="n in enhanceLevels" :key="'e'+n" :value="Number(n)">{{ n }}</option>
                </select>
              </div>
              <div class="fg">
                <label>锻造</label>
                <select :disabled="!canEdit" v-model="selected.forge" @change="markDirty">
                  <option v-for="n in forgeLevels" :key="'f'+n" :value="Number(n)">{{ n }}</option>
                </select>
              </div>
            </div>
            <div class="fg2">
              <div class="fg">
                <label>耐久</label>
                <input type="number" min="0" :disabled="!canEdit" v-model.number="selected.durability" @change="markDirty">
              </div>
              <div class="fg">
                <label>封装</label>
                <span class="fg-chk"><input type="checkbox" :disabled="!canEdit" v-model="selected.seal" @change="markDirty"></span>
              </div>
            </div>
            <div class="fg2">
              <div class="fg">
                <label>红字</label>
                <select :disabled="!canEdit" v-model="selected.increase_type" @change="markDirty">
                  <option v-for="r in redTypes" :key="'r'+r.value" :value="Number(r.value)">{{ r.label }}</option>
                </select>
              </div>
              <div class="fg">
                <label>数值</label>
                <input type="number" min="0" :disabled="!canEdit" v-model.number="selected.increase_value" @change="markDirty">
              </div>
            </div>
            <template v-if="selected.kind === 'blob' && !selected.readonly">
              <div class="fw-sec" @click="toggleAdv">
                <span>高级</span>
                <span class="fw-tag" v-if="selected._adv">已改</span>
                <span class="spacer"></span>
                <span class="fw-caret" :class="{ open: advOpen }"></span>
              </div>
              <template v-if="advOpen">
                <div class="fg">
                  <label>宝珠</label>
                  <input type="number" min="0" :disabled="!canAdv" v-model.number="selected.orb" @change="lookupOrb">
                </div>
                <div class="fg-sub" v-if="selected.orb_name">{{ selected.orb_name }}</div>
                <div class="fg">
                  <label>异界</label>
                  <input type="text" maxlength="4" :disabled="!canAdv" v-model="selected.otherworld" @change="markAdv">
                </div>
                <div class="fg-sub warn" v-if="!sealDictLoaded">封印词典未加载</div>
                <div class="bp-seal-row" v-for="(s, i) in selected.seals" :key="i">
                  <span class="seal-no">{{ i + 1 }}</span>
                  <input class="seal-name" type="text" :disabled="!canAdv" v-model="s.name" :list="'bp-seal-opts-' + i" placeholder="封印" @input="onSealNameInput(i)" @change="onSealNamePick(i)">
                  <datalist :id="'bp-seal-opts-' + i">
                    <option v-for="o in sealOpts[i]" :key="o.id" :value="o.name">{{ o.id }}</option>
                  </datalist>
                  <input class="seal-id" type="number" min="0" max="255" :disabled="!canAdv" v-model.number="s.id" @change="onSealIdChange(i)">
                  <input class="seal-val" type="number" min="0" max="65535" :disabled="!canAdv" v-model.number="s.value" @change="markAdv">
                </div>
                <label class="check fw-check"><input type="checkbox" :disabled="!canAdv" v-model="selected.forth" @change="markAdv">第四词条</label>
                <div class="bp-hex-bar">
                  <span>Hex</span>
                  <span class="spacer"></span>
                  <button class="tbtn" type="button" @click="generateBytes">生成</button>
                  <button class="tbtn" type="button" :disabled="!canAdv" @click="importBytes">导入</button>
                  <button class="tbtn" type="button" @click="copyBytes">复制</button>
                </div>
                <textarea class="bp-hex" rows="4" v-model="hexText" spellcheck="false"></textarea>
              </template>
            </template>
            <div class="fw-del" v-if="deletes[selected.key]">已标记删除<a @click="undoDelete">撤销</a></div>
          </div>
          <div class="fw-foot">
            <button class="btn" type="button" @click="closeEditor">关闭</button>
            <button class="btn primary" type="button" :disabled="saving || !dirtyCount" @click="save">保存<template v-if="dirtyCount"> {{ dirtyCount }}</template></button>
          </div>
        </div>
      </div>
    `,
  };

  const MailLogPanel = {
    name: "mail-log-panel",
    mixins: [window.GmUI.ctxMixin],
    props: ["info", "current", "active"],
    data() {
      return {
        loading: false,
        includeReceived: true,
        items: [],
        picked: [],
        keyword: "",
      };
    },
    computed: {
      filtered() {
        const key = this.keyword.trim().toLowerCase();
        if (!key) return this.items;
        return this.items.filter((row) => {
          return [row.sender, row.item_name, row.item_id, row.kind, row.status]
            .join(" ")
            .toLowerCase()
            .indexOf(key) >= 0;
        });
      },
    },
    watch: {
      "current.cno"() {
        if (this.active === false) {
          this._needsReload = true;
          return;
        }
        this.load();
      },
      active(val) {
        if (val && this._needsReload) {
          this._needsReload = false;
          this.load();
        }
      },
    },
    mounted() {
      this.load();
    },
    methods: {
      rowClass({ row }) {
        return row && row.received ? "row-deleted" : "";
      },
      async load() {
        this.hideCtx();
        this.picked = [];
        if (!this.info.db_connected || !U.hasChar(this.current)) {
          this.items = [];
          return;
        }
        this.loading = true;
        try {
          const data = await window.gmApi.call("list_mails", this.current.cno, this.includeReceived);
          this.items = (data && data.items) || [];
        } catch (err) {
          this.items = [];
          U.toast("error", U.errText(err));
        } finally {
          this.loading = false;
          this.$nextTick(() => {
            if (this.$refs.table && this.$refs.table.clearSelection) this.$refs.table.clearSelection();
          });
        }
      },
      onPicked(rows) {
        this.picked = rows || [];
      },
      onMailCtx(row, _column, event) {
        event.preventDefault();
        const table = this.$refs.table;
        const already = this.picked.some((item) => item.postal_id === row.postal_id);
        if (table && !already) {
          table.clearSelection();
          table.toggleRowSelection(row, true);
          this.picked = [row];
        }
        this.openCtx(event, "mail", row);
      },
      async deletePicked() {
        if (!U.requireChar(this.current)) return;
        if (!this.picked.length) {
          U.toast("warning", "请先勾选邮件");
          return;
        }
        const ok = await U.confirm("删除选中的 " + this.picked.length + " 封邮件？", "删除邮件", "warning");
        if (!ok) return;
        try {
          const ids = this.picked.map((row) => row.postal_id);
          const data = await window.gmApi.call("delete_mails", this.current.cno, ids);
          U.toast("success", "已删除 " + ((data && data.deleted) || 0) + " 封");
          await this.load();
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.hideCtx();
        }
      },
      async clearAll() {
        if (!U.requireChar(this.current)) return;
        const ok = await U.confirm("清空当前角色全部邮件？此操作不可恢复。", "清空邮件", "warning");
        if (!ok) return;
        try {
          const data = await window.gmApi.call("clear_mails", this.current.cno);
          U.toast("success", (data && data.message) || "已清空");
          await this.load();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
    },
    template: `
      <div class="bp-panel">
        <div class="bp-bar">
          <button class="btn" type="button" :disabled="loading" @click="load">刷新</button>
          <button class="btn danger" type="button" :disabled="!picked.length" @click="deletePicked">删除选中</button>
          <button class="btn danger" type="button" @click="clearAll">清空全部</button>
          <label class="pvf-detail-check">
            <input type="checkbox" v-model="includeReceived" @change="load"> 含已领取
          </label>
          <input class="bp-filter" type="text" v-model="keyword" placeholder="筛选发件人 / 物品">
          <span class="hint">{{ filtered.length }} 封 · 可多选后右键删除</span>
        </div>
        <div class="bp-table mail-log-table" v-loading="loading">
          <gm-table
            ref="table"
            :data="filtered"
            height="100%"
            row-key="postal_id"
            empty-text="没有邮件记录"
            :row-class-name="itemRowClassWith(rowClass)"
            @selection-change="onPicked"
            @row-contextmenu="onMailCtx"
          >
            <gm-col type="selection" width="36" />
            <gm-col prop="occ_time" label="时间" width="160" />
            <gm-col prop="sender" label="发件人" width="120" show-overflow-tooltip />
            <gm-col prop="item_name" label="物品" min-width="160" show-overflow-tooltip>
              <template #default="{ row }">
                <span class="item-cell">
                  <item-icon :id="row.item_id" :size="22" />
                  <item-name :id="row.item_id" :name="row.item_name" :rarity="row.rarity" />
                </span>
              </template>
            </gm-col>
            <gm-col prop="item_id" label="代码" width="90" />
            <gm-col prop="num" label="数量" width="70" />
            <gm-col prop="gold" label="金币" width="80" />
            <gm-col prop="kind" label="类型" width="70" />
            <gm-col prop="status" label="状态" width="80" />
          </gm-table>
        </div>
        <div v-show="ctx.visible" class="acct-ctx" :style="ctxStyle" @click.stop>
          <button class="ctx-item danger" type="button" @click="deletePicked">删除选中 ({{ picked.length || 0 }})</button>
        </div>
      </div>
    `,
  };

  const BatchMailPanel = {
    name: "batch-mail-panel",
    mixins: [window.GmUI.ctxMixin],
    props: ["info", "current"],
    data() {
      return {
        dedupe: true,
        sending: false,
        status: "点上方角色加入待发送列表，或用导入 txt",
        targets: [],
        items: [],
        pickedTargets: [],
        pickedItems: [],
        sender: "背包编辑工具",
        message: I.emptyMail().message,
        mailTypes: I.mailTypes,
        redTypes: I.redTypes,
        enhanceLevels: I.enhanceLevels,
        forgeLevels: I.forgeLevels,
        dlg: { visible: false, mode: "add", index: -1 },
        form: I.emptyMail(),
        itemKeyword: "",
        itemLoading: false,
        searchItems: [],
        seq: 1,
        targetW: 280,
      };
    },
    methods: {
      startTargetResize(event) {
        U.startSplitDrag({
          event,
          axis: "x",
          min: 190,
          max: 480,
          startSize: this.targetW,
          onMove: (v) => { this.targetW = v; },
        });
      },
      attrSummary(row) {
        const parts = [];
        const enhance = Number(row.enhance || 0);
        const forge = Number(row.forge || 0);
        if (enhance > 0) parts.push("强化+" + enhance);
        if (forge > 0) parts.push("锻造" + forge);
        // 红字类型名只用 gmItem.redTypes（和编辑表单同一份），别再写第二份：
        // 这里曾经写成「体力/精神/力量/智力」，列表和表单文案不一致。
        const red = Number(row.increase_type || 0);
        const redVal = Number(row.increase_value || 0);
        if (red > 0 && redVal > 0) {
          const redHit = I.redTypes.find((item) => Number(item.value) === red);
          parts.push("红字" + ((redHit && redHit.label) || "") + redVal);
        }
        if (Number(row.endurance || 0) > 0) parts.push("耐久" + row.endurance);
        const flags = [];
        if (row.seal) flags.push("封");
        if (row.topGrade) flags.push("最");
        if (flags.length) parts.push(flags.join(""));
        return parts.length ? parts.join(" / ") : "-";
      },
      addChar(row, quiet) {
        if (!row || !row.cno) return "skip";
        if (row.deleted) {
          if (!quiet) this.status = (row.name || row.cno) + " 已删除，不能加入";
          return "deleted";
        }
        if (this.dedupe && this.targets.some((item) => item.cno === row.cno)) {
          if (!quiet) this.status = (row.name || row.cno) + " 已在待发送列表中";
          return "dup";
        }
        this.targets.push({
          uid: row.uid,
          cno: row.cno,
          name: row.name || "",
          lev: row.lev,
          job_name: row.job_name || "",
          account: row.account || "",
        });
        if (!quiet) this.status = "已加入 " + (row.name || "") + " (" + row.cno + ")";
        return "added";
      },
      addChars(rows, source) {
        const list = rows || [];
        let added = 0;
        let dup = 0;
        let deleted = 0;
        list.forEach((row) => {
          const result = this.addChar(row, true);
          if (result === "added") added += 1;
          else if (result === "dup") dup += 1;
          else if (result === "deleted") deleted += 1;
        });
        const label = source || "列表";
        if (added) {
          const parts = ["已从" + label + "加入 " + added + " 个角色"];
          if (dup) parts.push("重复 " + dup);
          if (deleted) parts.push("已删除 " + deleted);
          this.status = parts.join("，");
        } else if (dup) {
          this.status = label + " 下的角色已全部在待发送列表中";
        } else {
          this.status = label + " 下没有可加入的角色";
        }
        return added;
      },
      addCurrent() {
        if (!U.requireChar(this.current)) return;
        this.addChar(this.current);
      },
      onPickTargets(rows) {
        this.pickedTargets = rows || [];
      },
      onPickItems(rows) {
        this.pickedItems = rows || [];
      },
      onTargetCtx(_row, _col, event) {
        this.openCtx(event, "target");
      },
      onItemCtx(_row, _col, event) {
        this.openCtx(event, "item");
      },
      removeTargets(rows) {
        const list = rows && rows.length ? rows : this.pickedTargets;
        if (!list.length) {
          this.status = "请先选择要移除的角色";
          return;
        }
        const cnos = new Set(list.map((row) => row.cno));
        this.targets = this.targets.filter((row) => !cnos.has(row.cno));
        this.pickedTargets = [];
        this.hideCtx();
        this.status = "已移除 " + list.length + " 个待发送角色";
      },
      async clearTargets() {
        if (!this.targets.length) {
          this.status = "待发送角色列表已经是空的";
          return;
        }
        const ok = await U.confirm("确定清空待发送角色列表吗？", "确认清空");
        if (!ok) return;
        this.targets = [];
        this.pickedTargets = [];
        this.status = "已清空待发送角色列表";
      },
      removeItems(rows) {
        const list = rows && rows.length ? rows : this.pickedItems;
        if (!list.length) {
          this.status = "请先选择要移除的道具";
          return;
        }
        const keys = new Set(list.map((row) => row.key));
        this.items = this.items.filter((row) => !keys.has(row.key));
        this.pickedItems = [];
        this.hideCtx();
        this.status = "已移除 " + list.length + " 条待发送道具";
      },
      async clearItems() {
        if (!this.items.length) {
          this.status = "待发送道具列表已经是空的";
          return;
        }
        const ok = await U.confirm("确定清空待发送道具列表吗？", "确认清空");
        if (!ok) return;
        this.items = [];
        this.pickedItems = [];
        this.status = "已清空待发送道具列表";
      },
      openAdd() {
        this.form = I.emptyMail();
        this.form.message = this.message;
        this.dlg = { visible: true, mode: "add", index: -1 };
        this.searchItems = [];
      },
      onItemDbl(row) {
        if (!row) return;
        this.pickedItems = [row];
        this.openEdit();
      },
      openEdit() {
        const row = this.pickedItems[0];
        if (!row) {
          this.status = "请先选择要编辑的道具";
          return;
        }
        this.form = {
          type: row.mail_type,
          item_id: row.item_id || "",
          item_name: row.item_name || "",
          num: row.num,
          gold: row.gold,
          enhance: String(row.enhance || 0),
          forge: String(row.forge || 0),
          endurance: row.endurance,
          topGrade: !!row.topGrade,
          seal: !!row.seal,
          increase_type: String(row.increase_type || 0),
          increase_value: row.increase_value,
          message: this.message,
        };
        this.dlg = { visible: true, mode: "edit", index: this.items.findIndex((item) => item.key === row.key) };
        this.searchItems = [];
      },
      closeDlg() {
        this.dlg.visible = false;
      },
      pickSearch(row) {
        if (!row) return;
        this.form.item_id = row.id;
        this.form.item_name = row.name || "";
      },
      async lookupItem() {
        const id = Number(this.form.item_id || 0);
        if (!id) {
          this.form.item_name = "金币邮件 / 未选择道具";
          return;
        }
        try {
          const data = await window.gmApi.call("get_item_info", id);
          this.form.item_name = data && data.found ? data.name : "未知代码 " + id;
        } catch (err) {
          this.form.item_name = "";
        }
      },
      async searchItemCodes() {
        this.itemLoading = true;
        try {
          const data = await window.gmApi.call("search_items", this.itemKeyword, 200);
          this.searchItems = (data && data.items) || [];
          if (!(data && data.pvf_loaded)) U.toast("warning", "还没加载 PVF，可手动填物品代码");
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.itemLoading = false;
        }
      },
      async saveItem() {
        try {
          const data = await window.gmApi.call("normalize_batch_item", {
            mail_type: this.form.type,
            item_id: this.form.item_id,
            item_name: this.form.item_name,
            num: this.form.num,
            gold: this.form.gold,
            enhance: this.form.enhance,
            forge: this.form.forge,
            endurance: this.form.endurance,
            increase_type: this.form.increase_type,
            increase_value: this.form.increase_value,
            seal: this.form.seal,
            topGrade: this.form.topGrade,
          });
          const row = Object.assign({ key: "bm-" + this.seq }, data);
          this.seq += 1;
          if (this.dlg.mode === "edit" && this.dlg.index >= 0) {
            row.key = this.items[this.dlg.index].key;
            this.items.splice(this.dlg.index, 1, row);
            this.status = "已更新道具：" + (row.item_name || row.item_id);
          } else {
            this.items.push(row);
            this.status = "已添加道具：" + (row.item_name || row.item_id);
          }
          this.closeDlg();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      invalidHint(rows) {
        if (!rows || !rows.length) return "";
        return "\n未识别：\n" + rows.slice(0, 10).map((item) => "第 " + (item.line || "?") + " 行 " + (item.reason || item.text || "")).join("\n");
      },
      async importTargets() {
        if (!U.requireDb(this.info)) return;
        try {
          const data = await window.gmApi.call("batch_import_targets");
          if (!data || data.cancelled) return;
          const added = this.addChars(data.characters, "导入");
          this.status =
            "导入玩家角色完成：新增 " +
            added +
            "，无效 " +
            (data.invalid_count || 0);
          if (data.invalid && data.invalid.length) U.toast("warning", this.status + this.invalidHint(data.invalid));
          else U.toast("success", this.status);
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async exportTargets() {
        try {
          const data = await window.gmApi.call("batch_export_targets", this.targets);
          if (!data || data.cancelled) return;
          this.status = "已导出 " + ((data && data.count) || this.targets.length) + " 个玩家角色";
          U.toast("success", this.status);
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async importItems() {
        try {
          const data = await window.gmApi.call("batch_import_items");
          if (!data || data.cancelled) return;
          (data.items || []).forEach((item) => {
            this.items.push(Object.assign({ key: "bm-" + this.seq }, item));
            this.seq += 1;
          });
          this.status = "导入物品完成：新增 " + ((data && data.added) || 0) + "，无效 " + ((data && data.invalid_count) || 0);
          if (data.invalid && data.invalid.length) U.toast("warning", this.status + this.invalidHint(data.invalid));
          else U.toast("success", this.status);
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async exportItems() {
        try {
          const data = await window.gmApi.call("batch_export_items", this.items);
          if (!data || data.cancelled) return;
          this.status = "已导出 " + ((data && data.count) || this.items.length) + " 条待发送道具";
          U.toast("success", this.status);
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      previewLines(list, textFn) {
        const limit = 10;
        const lines = list.slice(0, limit).map(textFn);
        if (list.length > limit) lines.push("...其余 " + (list.length - limit) + " 条省略");
        return lines.join("\n") || "无";
      },
      async sendAll() {
        if (!U.requireDb(this.info)) return;
        if (!this.targets.length) {
          U.toast("warning", "请先添加待发送角色");
          return;
        }
        if (!this.items.length && !String(this.message || "").trim()) {
          U.toast("warning", "请至少添加一条道具，或填写邮件内容");
          return;
        }
        const ok = await U.confirm(
          "确定发送批量邮件吗？\n\n目标角色：" +
            this.targets.length +
            " 个\n道具条目：" +
            this.items.length +
            " 条\n发件人：" +
            this.sender +
            "\n\n角色预览（前 10 条）：\n" +
            this.previewLines(this.targets, (row) => (row.name || "-") + "(" + row.cno + ")") +
            "\n\n道具预览（前 10 条）：\n" +
            (this.items.length
              ? this.previewLines(this.items, (row) => row.item_name || "未知道具")
              : "仅发送邮件文本"),
          "发送确认"
        );
        if (!ok) return;
        this.sending = true;
        this.status = "批量邮件开始发送...";
        try {
          const data = await window.gmApi.call(
            "send_mail_batch",
            this.targets,
            this.items,
            this.sender,
            this.message
          );
          this.status = (data && data.message) || "发送完成";
          if (data && data.failed && data.failed.length) {
            U.toast(
              "warning",
              this.status +
                "\n失败：\n" +
                data.failed.slice(0, 10).map((item) => (item.name || item.cno) + "：" + item.error).join("\n")
            );
          } else {
            U.toast("success", this.status);
          }
        } catch (err) {
          U.toast("error", U.errText(err));
          this.status = U.errText(err);
        } finally {
          this.sending = false;
        }
      },
    },
    template: `
      <div class="bm-panel">
        <div class="bm-main">
          <section class="bm-col targets" :style="{ flex: '0 0 ' + targetW + 'px', width: targetW + 'px' }">
            <div class="pane-head">待发送角色</div>
            <div class="bp-bar">
              <label class="pvf-detail-check"><input type="checkbox" v-model="dedupe"> 去重</label>
              <button class="btn" type="button" @click="addCurrent">加入当前</button>
              <button class="btn" type="button" @click="removeTargets()">移除</button>
              <button class="btn" type="button" @click="clearTargets">清空</button>
            </div>
            <div class="bp-table">
              <gm-table
                :data="targets"
                height="100%"
                row-key="cno"
                empty-text="还没有角色"
                @selection-change="onPickTargets"
                @row-contextmenu="onTargetCtx"
              >
                <gm-col type="selection" width="36" />
                <gm-col prop="name" label="玩家名字" min-width="100" show-overflow-tooltip />
                <gm-col prop="cno" label="编号" width="70" />
                <gm-col prop="lev" label="等级" width="52" />
              </gm-table>
            </div>
          </section>
          <div class="pane-split-handle" title="拖动调整角色列表宽度；双击恢复" @mousedown.prevent="startTargetResize" @dblclick="targetW = 280"></div>
          <section class="bm-col items">
            <div class="pane-head">待发送道具</div>
            <div class="bp-bar">
              <button class="btn primary" type="button" @click="openAdd">添加</button>
              <button class="btn" type="button" @click="openEdit">编辑</button>
              <button class="btn" type="button" @click="removeItems()">移除</button>
              <button class="btn" type="button" @click="clearItems">清空</button>
            </div>
            <div class="bp-table">
              <gm-table
                :data="items"
                height="100%"
                row-key="key"
                empty-text="还没有道具。可不填道具，只发邮件文本。"
                :row-class-name="itemRowClass"
                @selection-change="onPickItems"
                @row-click="pickedItems = [$event]"
                @row-dblclick="onItemDbl"
                @row-contextmenu="onItemCtx"
              >
                <gm-col type="selection" width="36" />
                <gm-col prop="mail_type" label="类型" width="88" />
                <gm-col prop="item_name" label="物品名字" min-width="140" show-overflow-tooltip>
                  <template #default="{ row }">
                    <span class="item-cell">
                      <item-icon :id="row.item_id" :size="22" />
                      <item-name :id="row.item_id" :name="row.item_name" :rarity="row.rarity" />
                    </span>
                  </template>
                </gm-col>
                <gm-col prop="item_id" label="代码" width="80" />
                <gm-col prop="num" label="数量" width="58" />
                <gm-col prop="gold" label="金币" width="70" />
                <gm-col label="属性" min-width="150" show-overflow-tooltip>
                  <template #default="{ row }">{{ attrSummary(row) }}</template>
                </gm-col>
              </gm-table>
            </div>
          </section>
        </div>
        <div class="bm-msg">
          <label class="mail-field"><span>发件人</span><input type="text" v-model="sender"></label>
          <label class="mail-message" style="flex:1;margin:0">
            <span>邮件内容</span>
            <textarea v-model="message"></textarea>
          </label>
        </div>
        <div class="bm-foot">
          <span class="bm-status">{{ status }}</span>
          <button class="btn" type="button" @click="importTargets">导入玩家角色</button>
          <button class="btn" type="button" @click="exportTargets">导出玩家角色</button>
          <button class="btn" type="button" @click="importItems">导入物品</button>
          <button class="btn" type="button" @click="exportItems">导出物品</button>
          <button class="btn primary" type="button" :disabled="sending" @click="sendAll">批量发送</button>
        </div>
        <div v-show="ctx.visible && ctx.kind === 'target'" class="acct-ctx" :style="ctxStyle" @click.stop>
          <button class="ctx-item danger" type="button" @click="removeTargets()">删除选中 ({{ pickedTargets.length || 0 }})</button>
        </div>
        <div v-show="ctx.visible && ctx.kind === 'item'" class="acct-ctx" :style="ctxStyle" @click.stop>
          <button class="ctx-item" type="button" @click="openEdit(); hideCtx()">编辑</button>
          <button class="ctx-item danger" type="button" @click="removeItems()">删除选中 ({{ pickedItems.length || 0 }})</button>
        </div>
        <div class="dlg-mask" v-if="dlg.visible" @click.self="closeDlg">
          <div class="dlg bm-dlg">
            <h3>{{ dlg.mode === 'edit' ? '编辑邮件道具' : '添加邮件道具' }}</h3>
            <div class="bm-dlg-grid">
              <div class="mail-form">
                <label class="mail-field">
                  <span>类型</span>
                  <select v-model="form.type">
                    <option v-for="t in mailTypes" :key="t" :value="t">{{ t }}</option>
                  </select>
                </label>
                <label class="mail-field">
                  <span>代码</span>
                  <input type="text" v-model="form.item_id" @blur="lookupItem" @keydown.enter="lookupItem">
                </label>
                <div class="item-name item-name-row"><item-icon :id="form.item_id" :size="22" /><item-name :id="form.item_id" :name="form.item_name" placeholder="金币邮件 / 未选择道具" /></div>
                <div class="mail-two">
                  <label class="mail-field"><span>数量</span><input type="number" min="0" v-model.number="form.num"></label>
                  <label class="mail-field"><span>金币</span><input type="number" min="0" v-model.number="form.gold"></label>
                </div>
                <div class="mail-two">
                  <label class="mail-field">
                    <span>强化</span>
                    <select v-model="form.enhance">
                      <option v-for="n in enhanceLevels" :key="'e'+n" :value="n">{{ n }}</option>
                    </select>
                  </label>
                  <label class="mail-field">
                    <span>锻造</span>
                    <select v-model="form.forge">
                      <option v-for="n in forgeLevels" :key="'f'+n" :value="n">{{ n }}</option>
                    </select>
                  </label>
                </div>
                <div class="mail-two">
                  <label class="mail-field"><span>耐久</span><input type="number" min="0" v-model.number="form.endurance"></label>
                  <label class="mail-check">
                    <input type="checkbox" v-model="form.topGrade"> 最上级
                    <input type="checkbox" v-model="form.seal"> 封装
                  </label>
                </div>
                <label class="mail-field">
                  <span>红字</span>
                  <select v-model="form.increase_type">
                    <option v-for="r in redTypes" :key="'r'+r.value" :value="r.value">{{ r.label }}</option>
                  </select>
                </label>
                <label class="mail-field">
                  <span>数值</span>
                  <input type="number" min="0" v-model.number="form.increase_value">
                </label>
              </div>
              <div class="bm-search">
                <div class="searcher-bar">
                  <input type="text" v-model="itemKeyword" placeholder="关键词，回车查询" @keydown.enter="searchItemCodes">
                  <button class="btn primary" type="button" @click="searchItemCodes">查询</button>
                </div>
                <div class="searcher-table" v-loading="itemLoading">
                  <gm-table :data="searchItems" height="100%" highlight-current-row empty-text="输入关键词查询" :row-class-name="itemRowClass" @row-click="pickSearch">
                    <gm-col prop="name" label="道具名称" min-width="160" show-overflow-tooltip>
                      <template #default="{ row }">
                        <span class="item-cell">
                          <item-icon :id="row.id" :size="22" />
                          <item-name :id="row.id" :name="row.name" />
                        </span>
                      </template>
                    </gm-col>
                    <gm-col prop="id" label="代码" width="80" />
                  </gm-table>
                </div>
              </div>
            </div>
            <div class="dlg-actions">
              <button class="btn primary" type="button" @click="saveItem">{{ dlg.mode === 'edit' ? '保存修改' : '加入清单' }}</button>
              <button class="btn" type="button" @click="closeDlg">取消</button>
            </div>
          </div>
        </div>
      </div>
    `,
  };

  // 每个 account-picker 实例一份状态（工厂）。共用一份会被 3 个页面串台：
  // 账号管理 / 角色备份还原 / 物品高级编辑都嵌了这个组件，而 keep-alive 让它们同时活着。
  function makePickerStore() {
    return {
      keyword: "",
      searchType: "all",
      loading: false,
      loadingMoreAccounts: false,
      loadingMoreChars: false,
      hasMoreAccounts: false,
      hasMoreChars: false,
      isBrowseAll: false,
      charListMode: "all",
      accounts: [],
      characters: [],
      selectedUid: null,
      jobs: [],
    };
  }

  window.AccountPicker = {
    name: "account-picker",
    mixins: [window.GmUI.ctxMixin],
    props: {
      info: null,
      current: null,
      focus: null,
    },
    emits: ["select-char", "select-account", "chars-loaded", "open", "focus-done"],
    data() {
      return {
        store: makePickerStore(),
        searchSeq: 0, // 「过期响应」判断也必须是实例级的，共享会让三个页面互相丢结果
        pwd: { visible: false, uid: null, account: "", a: "", b: "", md5: false },
        // 跨页定位时闪一下命中的账号行 / 角色行（否则用户看不出跳到了谁）
        focusUid: 0,
        focusCno: 0,
        acctPaneH: 180,
        acctSeq: 0,
        charBusy: false,
        // 两张表只渲染当前一页，每页行数跟着窗格高度走
        accPage: 1,
        accSize: 10,
        chPage: 1,
        chSize: 10,
      };
    },
    computed: {
      accPages() {
        return Math.max(1, Math.ceil(this.store.accounts.length / this.accSize));
      },
      chPages() {
        return Math.max(1, Math.ceil(this.store.characters.length / this.chSize));
      },
      accView() {
        const p = Math.min(this.accPage, this.accPages);
        return this.store.accounts.slice((p - 1) * this.accSize, p * this.accSize);
      },
      chView() {
        const p = Math.min(this.chPage, this.chPages);
        return this.store.characters.slice((p - 1) * this.chSize, p * this.chSize);
      },
      accMore() {
        return this.store.hasMoreAccounts && this.store.isBrowseAll;
      },
      chMore() {
        return this.store.hasMoreChars && this.store.isBrowseAll && this.store.charListMode === "all";
      },
    },
    watch: {
      // 整张表换了（新查询 / 换账号）回第一页；loadMore 是 push，不会触发
      "store.accounts"() {
        this.accPage = 1;
        this.refit();
      },
      "store.characters"() {
        this.chPage = this.pageOfCur();
        this.refit();
      },
      "info.db_connected"(val) {
        // 有 focus 在排队时不要抢着搜一遍，否则会把定位用的
        // 「查询方式」顶掉，顶部搜索框和当前角色就对不上了。
        if (val && !this.focus && !this.store.accounts.length && !this.store.characters.length) this.search(this.store.searchType || "all");
        if (!val) {
          this.store.accounts = [];
          this.store.characters = [];
          this.store.selectedUid = null;
          this.store.hasMoreAccounts = false;
          this.store.hasMoreChars = false;
          this.store.isBrowseAll = false;
        }
      },
      focus: {
        immediate: true,
        handler(val) {
          if (val) this.applyFocus(val);
        },
      },
    },
    mounted() {
      const aw = this.$refs.accWrap;
      const cw = this.$refs.chWrap;
      this._fits = [];
      this._unwheels = [];
      if (aw) {
        this._fits.push(U.watchFitRows(aw, (n) => {
          const start = (this.accPage - 1) * this.accSize;
          this.accSize = n;
          this.accPage = Math.floor(start / n) + 1;
        }, { min: 3 }));
        this._unwheels.push(U.wheelPager(aw, (d) => this.wheelList("accounts", d)));
      }
      if (cw) {
        this._fits.push(U.watchFitRows(cw, (n) => {
          const start = (this.chPage - 1) * this.chSize;
          this.chSize = n;
          this.chPage = Math.floor(start / n) + 1;
        }, { min: 3 }));
        this._unwheels.push(U.wheelPager(cw, (d) => this.wheelList("characters", d)));
      }
      this.loadJobs();
      if (this.info && this.info.db_connected && !this.focus && !this.store.characters.length) this.search(this.store.searchType || "all");
    },
    beforeUnmount() {
      (this._fits || []).forEach((f) => f.stop());
      (this._unwheels || []).forEach((fn) => fn());
    },
    methods: {
      /** 滚轮翻页（同一帧滚的几格合成一次 d）。后面的页正在取时返回 false，滚轮那边下一帧再试。 */
      wheelList(target, d) {
        if (target === "accounts" ? this.store.loadingMoreAccounts : this.store.loadingMoreChars) return false;
        this.stepList(target, d);
        return true;
      },
      /** 翻 d 页（可以一次翻好几页，超出两头就停在第一页 / 最后一页）；翻过已加载的最后一页且后端还有，就先取下一批再翻。 */
      async stepList(target, d) {
        const isAcc = target === "accounts";
        const pagesNow = () => (isAcc ? this.accPages : this.chPages);
        const page = isAcc ? this.accPage : this.chPage;
        let next = Math.max(1, page + d);
        if (next > pagesNow()) {
          if (isAcc ? this.accMore : this.chMore) await this.loadMore(target);
          next = Math.min(next, pagesNow());
        }
        if (next < 1 || next === page) return;
        if (isAcc) this.accPage = next;
        else this.chPage = next;
      },
      /** 数据到位后按真实行高再量一次。 */
      refit() {
        this.$nextTick(() => (this._fits || []).forEach((f) => f.check()));
      },
      /** 当前角色在角色表的哪一页（不在就第一页）。 */
      pageOfCur() {
        const cno = Number((this.current && this.current.cno) || this.focusCno || 0);
        if (!cno) return 1;
        const idx = this.store.characters.findIndex((c) => Number(c.cno) === cno);
        return idx >= 0 ? Math.floor(idx / this.chSize) + 1 : 1;
      },
      /** 定位命中的账号行 / 角色行一直保留高亮（不闪动画、不自动消失）。 */
      focusedRowClass(kind, row) {
        if (!row) return "";
        if (kind === "account" && this.focusUid && Number(row.uid) === Number(this.focusUid)) return "row-focus";
        if (kind === "char" && this.focusCno && Number(row.cno) === Number(this.focusCno)) return "row-focus";
        return "";
      },
      /** 角色条的「角色操作 ▾」按钮：在按钮下方弹出和右键相同的角色菜单。 */
      openCharMenuAt(event, row) {
        if (!row || !row.cno) return;
        const btn = event && event.currentTarget ? event.currentTarget.getBoundingClientRect() : null;
        const fake = btn ? { clientX: btn.left, clientY: btn.bottom + 2 } : event;
        this.openCtx(fake, "char", Object.assign({}, row));
      },
      /** 角色条的「登录此账号」：复用右键菜单同一套逻辑。 */
      loginRow(row) {
        if (!row || !row.uid) return;
        this.ctx.row = Object.assign({}, row);
        this.loginThisAccount();
      },
      startAcctPaneResize(event) {
        const box = this.$refs.acctTables;
        const maxH = box ? Math.max(110, box.getBoundingClientRect().height - 110) : 340;
        U.startSplitDrag({
          event,
          axis: "y",
          min: 80,
          max: maxH,
          startSize: this.acctPaneH,
          onMove: (v) => { this.acctPaneH = v; },
        });
      },
      /** 定位：顶部搜索框填账号（或角色名 / CID）并查询，再选中目标角色。 */
      async applyFocus(focus) {
        const rawMode = String(focus.search_mode || focus.search_type || "account");
        const mode = rawMode === "cNo" ? "cid" : rawMode;
        const keyword = String(focus.keyword == null ? "" : focus.keyword).trim();
        if (!keyword) {
          this.$emit("focus-done");
          return;
        }
        // 先把顶部搜索框摆成定位要的样子，再查
        this.store.searchType = mode;
        this.store.keyword = keyword;
        await this.search(mode);
        this.store.searchType = mode;
        this.store.keyword = keyword;
        const target = focus.cno
          ? this.store.characters.find((item) => Number(item.cno) === Number(focus.cno))
          : null;
        if (target) {
          // 命中的账号行 + 角色行一直高亮，用户一眼看出跳到了谁。
          this.focusUid = Number(target.uid) || 0;
          this.focusCno = Number(target.cno) || 0;
          this.store.selectedUid = target.uid;
          const ai = this.store.accounts.findIndex((a) => Number(a.uid) === Number(target.uid));
          if (ai >= 0) this.accPage = Math.floor(ai / this.accSize) + 1;
          this.chPage = this.pageOfCur();
          // 必须先 emit select-char（外层要靠它把 focus 转给下面板），
          // 再 emit focus-done 收尾；反了的话外层已经清掉 pickerF，定位就丢了。
          this.onChar(target);
          this.$emit("focus-done");
          return;
        }
        U.log("定位失败：这个查询里没有 CID " + (focus.cno || "?"), "warn", "账号");
        this.$emit("focus-done");
      },
      async loadJobs() {
        if (this.store.jobs.length) return;
        try {
          const data = await window.gmApi.call("job_catalog");
          this.store.jobs = (data && data.jobs) || [];
        } catch (err) {
          this.store.jobs = [];
        }
      },
      async search(type) {
        if (!U.requireDb(this.info)) return;
        const seq = ++this.searchSeq;
        this.acctSeq++;
        this.charBusy = false;
        const kw = String(this.store.keyword || "").trim();
        const isBrowse = !kw;
        this.store.searchType = type;
        this.store.loading = true;
        this.store.isBrowseAll = isBrowse;
        this.store.charListMode = isBrowse ? "all" : "search";
        this.store.hasMoreAccounts = false;
        this.store.hasMoreChars = false;
        this.hideCtx();
        try {
          const data = await window.gmApi.call("search_characters", kw, type, 100, 0, "both");
          if (seq !== this.searchSeq) return;
          this.store.accounts = (data && data.accounts) || [];
          this.store.characters = (data && data.characters) || [];
          this.store.hasMoreAccounts = !!(isBrowse && data && data.has_more_accounts);
          this.store.hasMoreChars = !!(isBrowse && data && data.has_more_chars);
          this.store.selectedUid = null;
        } catch (err) {
          if (seq === this.searchSeq) U.toast("error", U.errText(err));
        } finally {
          if (seq === this.searchSeq) this.store.loading = false;
        }
      },
      async loadMore(target) {
        if (!this.info.db_connected || !this.store.isBrowseAll || this.store.loading) return;
        if (target === "accounts") {
          if (!this.store.hasMoreAccounts || this.store.loadingMoreAccounts) return;
          const seq = this.searchSeq;
          const offset = this.store.accounts.length;
          this.store.loadingMoreAccounts = true;
          try {
            const data = await window.gmApi.call("search_characters", "", "all", 100, offset, "accounts");
            if (seq !== this.searchSeq || !this.store.isBrowseAll) return;
            const more = (data && data.accounts) || [];
            if (more.length) {
              const seen = new Set(this.store.accounts.map((a) => Number(a.uid)));
              more.forEach((a) => {
                if (!seen.has(Number(a.uid))) this.store.accounts.push(a);
              });
            }
            this.store.hasMoreAccounts = !!(data && data.has_more_accounts && more.length);
          } catch (_err) {
            this.store.hasMoreAccounts = false;
          } finally {
            this.store.loadingMoreAccounts = false;
          }
          return;
        }
        if (target === "characters") {
          if (this.store.charListMode !== "all" || !this.store.hasMoreChars || this.store.loadingMoreChars) return;
          const seq = this.searchSeq;
          const offset = this.store.characters.length;
          this.store.loadingMoreChars = true;
          try {
            const data = await window.gmApi.call("search_characters", "", "all", 100, offset, "characters");
            if (seq !== this.searchSeq || !this.store.isBrowseAll || this.store.charListMode !== "all") return;
            const more = (data && data.characters) || [];
            if (more.length) {
              const seen = new Set(this.store.characters.map((c) => Number(c.cno)));
              more.forEach((c) => {
                if (!seen.has(Number(c.cno))) this.store.characters.push(c);
              });
            }
            this.store.hasMoreChars = !!(data && data.has_more_chars && more.length);
          } catch (_err) {
            this.store.hasMoreChars = false;
          } finally {
            this.store.loadingMoreChars = false;
          }
        }
      },
      query() {
        const type = this.store.keyword.trim() ? (this.store.searchType || "all") : "all";
        this.search(type);
      },
      async loadOnline(kind) {
        if (!U.requireDb(this.info)) return;
        const seq = ++this.searchSeq;
        this.store.loading = true;
        this.store.isBrowseAll = false;
        this.store.charListMode = "online";
        this.store.hasMoreAccounts = false;
        this.store.hasMoreChars = false;
        this.hideCtx();
        try {
          const api = kind === "user" ? "list_online_accounts" : "list_online_characters";
          const data = await window.gmApi.call(api);
          if (seq !== this.searchSeq) return;
          this.store.accounts = (data && data.accounts) || [];
          this.store.characters = (data && data.characters) || [];
          this.store.selectedUid = null;
          const n = kind === "user" ? this.store.accounts.length : this.store.characters.length;
          U.toast("success", kind === "user" ? "在线账号 " + n + " 个" : "在线角色 " + n + " 个");
        } catch (err) {
          if (seq === this.searchSeq) U.toast("error", U.errText(err));
        } finally {
          if (seq === this.searchSeq) this.store.loading = false;
        }
      },
      async onAccount(row) {
        if (!row) return;
        const uid = Number(row.uid);
        if (Number(this.store.selectedUid) === uid && this.store.charListMode === "account" && !this.store.loading) return;
        const seq = ++this.acctSeq;
        this.store.selectedUid = row.uid;
        // 搜索框跟着显示当前选中，不再是孤立的空框
        if (row.name) { this.store.keyword = String(row.name); this.store.searchType = "account"; }
        this.store.charListMode = "account";
        this.store.hasMoreChars = false;
        this.hideCtx();
        const cache = this._charCache || (this._charCache = new Map());
        const cached = cache.get(uid);
        if (cached) {
          this.store.characters = cached;
          this.$emit("chars-loaded", { account: row, characters: cached });
        } else {
          this.store.characters = [];
        }
        // 外层 select-account 推迟到下一帧，先让高亮和角色列表画出来
        setTimeout(() => { if (seq === this.acctSeq) this.$emit("select-account", row); }, 0);
        this.charBusy = true;
        try {
          const data = await window.gmApi.call("list_account_characters", row.uid);
          if (seq !== this.acctSeq) return;
          const chars = Object.freeze(((data && data.characters) || []).slice());
          cache.set(uid, chars);
          if (cache.size > 300) cache.delete(cache.keys().next().value);
          if (!cached || !this.sameChars(cached, chars)) {
            this.store.characters = chars;
            this.$emit("chars-loaded", { account: row, characters: chars });
          }
        } catch (err) {
          if (seq === this.acctSeq) U.toast("error", U.errText(err));
        } finally {
          if (seq === this.acctSeq) this.charBusy = false;
        }
      },
      sameChars(a, b) {
        if (!a || !b || a.length !== b.length) return false;
        for (let i = 0; i < a.length; i++) {
          const x = a[i];
          const y = b[i];
          if (x.cno !== y.cno || x.name !== y.name || x.lev !== y.lev || x.job_name !== y.job_name || !!x.online !== !!y.online || !!x.deleted !== !!y.deleted) return false;
        }
        return true;
      },
      isCurChar(c) {
        return !!(this.current && Number(this.current.cno) === Number(c.cno));
      },
      onChar(row) {
        if (!row) return;
        this.hideCtx();
        const acc = this.store.accounts.find((item) => item.uid === row.uid);
        this.store.selectedUid = row.uid;
        if (row.name) { this.store.keyword = String(row.name); this.store.searchType = "cName"; }
        const packed = Object.assign({}, row, { account: (acc && acc.name) || this.current.account || "" });
        this.$emit("select-char", packed);
      },
      onAccountCtx(row, _column, event) {
        event.preventDefault();
        this.store.selectedUid = row.uid;
        this.openCtx(event, "account", row);
      },
      onCharCtx(row, _column, event) {
        event.preventDefault();
        const acc = this.store.accounts.find((item) => item.uid === row.uid);
        const packed = Object.assign({}, row, {
          account: (acc && acc.name) || this.current.account || "",
        });
        this.onChar(packed);
        this.openCtx(event, "char", packed);
      },
      openPwd(row) {
        const target = row || this.ctx.row;
        if (!U.requireAccount(target)) return;
        this.pwd = {
          visible: true,
          uid: target.uid,
          account: target.name || "",
          a: "",
          b: "",
          md5: false,
        };
        this.hideCtx();
      },
      closePwd() {
        this.pwd.visible = false;
      },
      async submitPwd() {
        if (!this.pwd.a) {
          U.toast("warning", "请输入密码");
          return;
        }
        if (this.pwd.a !== this.pwd.b) {
          U.toast("error", "两次输入的密码不一致");
          return;
        }
        try {
          await window.gmApi.call("set_password", this.pwd.uid, this.pwd.a, this.pwd.md5);
          U.toast("success", "账号 [" + (this.pwd.account || this.pwd.uid) + "] 密码已修改");
          this.closePwd();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      needAccount() {
        const row = this.ctx.row;
        if (!row || !row.uid) {
          U.toast("warning", "请先选择账号");
          return null;
        }
        return row;
      },
      needChar() {
        const row = this.ctx.row;
        if (!row || !row.cno) {
          U.toast("warning", "请先选择角色");
          return null;
        }
        return row;
      },
      async loginThisAccount() {
        const row = this.needAccount();
        if (!row) return;
        // 直接启动，不弹确认（方便快速调试）
        this.hideCtx();
        try {
          const data = await window.gmApi.call("launcher_launch", {
            uid: row.uid,
            account: row.account || row.name || "",
          });
          U.toast("success", (data && data.message) || "客户端已启动");
        } catch (err) {
          U.toast("error", U.errText(err));
          this.$emit("open", "launcher");
        }
      },
      async copyCharField(field) {
        const row = this.needChar();
        if (!row) return;
        let text = "";
        if (field === "name") text = String(row.name || "");
        else if (field === "cno") text = String(row.cno || "");
        else if (field === "uid") text = String(row.uid || "");
        else if (field === "account") text = String(row.account || "");
        try {
          await U.copyText(text);
          U.toast("success", "已复制");
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.hideCtx();
        }
      },
      async runCharOp(api, argKind, confirmText) {
        const row = this.needChar();
        if (!row) return;
        const ok = await U.confirm(confirmText.replace("{char}", U.formatChar(row)), "确认");
        if (!ok) return;
        const arg = argKind === "uid" ? row.uid : row.cno;
        try {
          const data = await window.gmApi.call(api, arg);
          U.toast("success", (data && data.message) || "完成");
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.hideCtx();
        }
      },
      async doTransfer(job, grow) {
        const row = this.needChar();
        if (!row) return;
        const ok = await U.confirm(
          "将 " + U.formatChar(row) + " 转职为 " + job.name + " - " + grow.name + "？",
          "确认转职"
        );
        if (!ok) return;
        try {
          const data = await window.gmApi.call("transfer_job", row.cno, job.id, grow.id);
          U.toast("success", (data && data.message) || "转职成功");
          this.search(this.store.searchType);
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.hideCtx();
        }
      },
      async clearCharTab(tab, label) {
        const row = this.needChar();
        if (!row) return;
        const ok = await U.confirm(
          "确认为 " + U.formatChar(row) + " 清空" + label + "？此操作不可恢复。",
          "清空确认",
          "warning"
        );
        if (!ok) return;
        try {
          const data = await window.gmApi.call("clear_inventory_tab", row.cno, tab);
          U.toast("success", (data && data.message) || "已清空");
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.hideCtx();
        }
      },
      async copyField(field) {
        const row = this.needAccount();
        if (!row) return;
        try {
          let text = "";
          if (field === "uid") text = String(row.uid);
          else if (field === "name") text = String(row.name || "");
          else if (field === "password") {
            const data = await window.gmApi.call("get_password", row.uid);
            text = (data && data.password) || "";
            if (!text) {
              U.toast("warning", "无密码记录");
              return;
            }
          }
          await U.copyText(text);
          U.toast("success", "已复制");
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.hideCtx();
        }
      },
      async runAccountOp(api, confirmText, successText) {
        const row = this.needAccount();
        if (!row) return;
        const label = (row.name || "UID:" + row.uid) + " (UID:" + row.uid + ")";
        const ok = await U.confirm(confirmText.replace("{acc}", label), "确认");
        if (!ok) return;
        try {
          const data = await window.gmApi.call(api, row.uid);
          U.toast("success", successText.replace("{acc}", data && data.account ? data.account : label));
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.hideCtx();
        }
      },
    },
    template: `
      <div class="account-picker" :class="{ busy: store.loading || charBusy }">
        <div class="account-search">
          <div class="as-input-row">
            <select class="as-type-select" v-model="store.searchType">
              <option value="all">全部</option>
              <option value="account">账号</option>
              <option value="cName">角色</option>
              <option value="uid">UID</option>
              <option value="cid">CID</option>
            </select>
            <input type="text" v-model="store.keyword" placeholder="搜索" @keydown.enter="query">
            <button class="btn primary" type="button" @click="query">查询</button>
          </div>
          <div class="as-action-row">
            <button class="tbtn" type="button" @click="loadOnline('user')">在线账号</button>
            <button class="tbtn" type="button" @click="loadOnline('role')">在线角色</button>
            <button class="tbtn" type="button" @click="openPwd(store.accounts.find(a => a.uid === store.selectedUid) || ctx.row)">改密</button>
          </div>
        </div>
        <div class="as-progress"></div>

        <div class="account-tables" ref="acctTables">
          <div
            class="account-pane accounts"
            :style="{ flex: '0 0 ' + acctPaneH + 'px', height: acctPaneH + 'px' }"
          >
            <div class="pane-head">
              <span>账号</span>
              <span class="pane-pg" v-if="accPages > 1 || accMore">
                <button class="tbtn" type="button" :disabled="accPage <= 1" @click="stepList('accounts', -1)">上一页</button>
                <span>{{ accPage }}/{{ accPages }}{{ accMore ? '+' : '' }}</span>
                <button class="tbtn" type="button" :disabled="accPage >= accPages && !accMore" @click="stepList('accounts', 1)">下一页</button>
              </span>
              <span class="pane-count">{{ store.accounts.length }}{{ store.hasMoreAccounts ? '+' : '' }}</span>
            </div>
            <div class="pane-body mt-wrap" ref="accWrap">
              <table class="mt">
                <colgroup><col style="width:36px"><col style="width:80px"><col></colgroup>
                <thead><tr><th class="no"></th><th>UID</th><th>账号</th></tr></thead>
                <tbody>
                  <tr
                    v-for="(a, ai) in accView"
                    :key="a.uid"
                    :class="[a.uid === store.selectedUid ? 'on' : '', a.online ? 'row-online' : '', focusedRowClass('account', a)]"
                    @click="onAccount(a)"
                    @contextmenu.prevent="onAccountCtx(a, null, $event)"
                  ><td class="no">{{ (accPage - 1) * accSize + ai + 1 }}</td><td>{{ a.uid }}</td><td :title="a.name">{{ a.name }}</td></tr>
                </tbody>
              </table>
            </div>
          </div>
          <div
            class="pane-split-handle horizontal"
            @mousedown.prevent="startAcctPaneResize"
            @dblclick="acctPaneH = 180"
          ></div>
          <div class="account-pane chars">
            <div class="pane-head">
              <span>角色</span>
              <span class="pane-pg" v-if="chPages > 1 || chMore">
                <button class="tbtn" type="button" :disabled="chPage <= 1" @click="stepList('characters', -1)">上一页</button>
                <span>{{ chPage }}/{{ chPages }}{{ chMore ? '+' : '' }}</span>
                <button class="tbtn" type="button" :disabled="chPage >= chPages && !chMore" @click="stepList('characters', 1)">下一页</button>
              </span>
              <span class="pane-count">{{ store.characters.length }}{{ store.hasMoreChars && store.charListMode === 'all' ? '+' : '' }}</span>
            </div>
            <div class="pane-body mt-wrap" ref="chWrap">
              <table class="mt">
                <colgroup><col style="width:28px"><col style="width:50px"><col><col style="width:34px"><col style="width:58px"><col style="width:18px"></colgroup>
                <thead><tr><th class="no"></th><th>CID</th><th>角色</th><th>Lv</th><th>职业</th><th></th></tr></thead>
                <tbody>
                  <tr
                    v-for="(c, ci) in chView"
                    :key="c.cno"
                    :class="[isCurChar(c) ? 'on' : '', c.deleted ? 'row-deleted' : (c.online ? 'row-online' : ''), focusedRowClass('char', c)]"
                    @click="onChar(c)"
                    @contextmenu.prevent="onCharCtx(c, null, $event)"
                  >
                    <td class="no">{{ (chPage - 1) * chSize + ci + 1 }}</td>
                    <td>{{ c.cno }}</td>
                    <td :title="c.name">{{ c.name }}</td>
                    <td>{{ c.lev }}</td>
                    <td :title="c.job_name">{{ c.job_name }}</td>
                    <td><span v-if="c.deleted" class="st del">删</span><span v-else-if="c.online" class="st on"></span></td>
                  </tr>
                </tbody>
              </table>
            </div>
          </div>
        </div>

        <div
          v-show="ctx.visible && ctx.kind === 'account'"
          class="acct-ctx"
          :style="ctxStyle"
          @click.stop
        >
          <button class="ctx-item" type="button" @click="loginThisAccount">登录此账号</button>
          <div class="ctx-sep"></div>
          <button class="ctx-item" type="button" @click="copyField('uid')">复制 UID</button>
          <button class="ctx-item" type="button" @click="copyField('name')">复制账号</button>
          <button class="ctx-item" type="button" @click="copyField('password')">复制密码(MD5)</button>
          <div class="ctx-sep"></div>
          <button class="ctx-item" type="button" @click="openPwd(ctx.row)">重置密码</button>
          <button class="ctx-item" type="button" @click="runAccountOp('set_gm_account', '确认将 {acc} 设为 GM（权限 7）？', '已设置为 GM')">设置 GM 账号(权限7)</button>
          <button class="ctx-item" type="button" @click="runAccountOp('remove_gm_account', '确认取消 {acc} 的 GM 权限？', '已取消 GM 权限')">取消 GM 权限</button>
          <div class="ctx-sep"></div>
          <button class="ctx-item" type="button" @click="runAccountOp('unlock_all_character_slots', '确认为 {acc} 开启 24 个角色栏？', '已开启全部角色栏')">角色栏全开(24)</button>
          <button class="ctx-item" type="button" @click="runAccountOp('fix_login_6846', '确认为 {acc} 修复登录 6846？', '已处理 6846')">修复登录 6846</button>
          <button class="ctx-item" type="button" @click="runAccountOp('reset_create_character_count', '确认为 {acc} 重置今日创建次数？', '已重置创建次数')">临时允许多切 2 个角色</button>
        </div>

        <div
          v-show="ctx.visible && ctx.kind === 'char'"
          class="acct-ctx"
          :class="{ flip: ctx.flip }"
          :style="ctxStyle"
          @click.stop
        >
          <button class="ctx-item" type="button" @click="loginThisAccount">登录此账号</button>
          <div class="ctx-sep"></div>
          <div class="ctx-has-sub">
            <button class="ctx-item" type="button">角色转职</button>
            <div class="ctx-flyout">
              <div class="ctx-has-sub" v-for="job in store.jobs" :key="'job'+job.id">
                <button class="ctx-item" type="button">{{ job.name }}</button>
                <div class="ctx-flyout">
                  <button
                    class="ctx-item"
                    type="button"
                    v-for="grow in job.grows"
                    :key="'g'+job.id+'-'+grow.id"
                    @click="doTransfer(job, grow)"
                  >{{ grow.name }}</button>
                </div>
              </div>
            </div>
          </div>
          <div class="ctx-has-sub">
            <button class="ctx-item" type="button">超级功能</button>
            <div class="ctx-flyout">
              <button class="ctx-item" type="button" @click="runCharOp('misc_unlock_dungeon', 'uid', '确认为 {char} 开启全图全难度？')">全难度</button>
              <button class="ctx-item" type="button" @click="runCharOp('misc_max_expert', 'cno', '确认为 {char} 设置副职业满级？')">副职满级</button>
              <button class="ctx-item" type="button" @click="runCharOp('misc_unlimited_weight', 'cno', '确认为 {char} 开启无限负重？')">无限负重</button>
              <button class="ctx-item" type="button" @click="runCharOp('quest_reset_all', 'cno', '确认为 {char} 清理全部任务？此操作不可恢复。')">清理任务</button>
              <button class="ctx-item" type="button" @click="runCharOp('misc_unlock_equip_level', 'cno', '确认为 {char} 取消装备等级限制？')">无视穿戴</button>
              <button class="ctx-item" type="button" @click="runCharOp('misc_enable_lr_slot', 'cno', '确认为 {char} 开启左右槽？')">开左右槽</button>
              <button class="ctx-item" type="button" @click="runCharOp('misc_unlock_account_limit', 'uid', '确认为 {char} 解除账号限制？')">取消限制</button>
            </div>
          </div>
          <div class="ctx-has-sub">
            <button class="ctx-item" type="button">清空功能</button>
            <div class="ctx-flyout">
              <button class="ctx-item danger" type="button" @click="clearCharTab('mail', '邮件')">清空邮件</button>
              <button class="ctx-item danger" type="button" @click="clearCharTab('avatar', '时装')">清空时装</button>
              <button class="ctx-item danger" type="button" @click="clearCharTab('pet', '宠物')">清空宠物</button>
              <button class="ctx-item danger" type="button" @click="clearCharTab('inventory', '背包')">清空背包</button>
              <button class="ctx-item danger" type="button" @click="clearCharTab('equipslot', '穿戴栏')">清空穿戴</button>
              <button class="ctx-item danger" type="button" @click="clearCharTab('creature', '宠物装备')">清空宠装</button>
              <button class="ctx-item danger" type="button" @click="clearCharTab('cargo', '仓库')">清空仓库</button>
              <button class="ctx-item danger" type="button" @click="clearCharTab('account_cargo', '金库')">清空金库</button>
            </div>
          </div>
          <div class="ctx-has-sub">
            <button class="ctx-item" type="button">复制</button>
            <div class="ctx-flyout">
              <button class="ctx-item" type="button" @click="copyCharField('name')">复制角色名</button>
              <button class="ctx-item" type="button" @click="copyCharField('cno')">复制 CID</button>
              <button class="ctx-item" type="button" @click="copyCharField('uid')">复制 UID</button>
              <button class="ctx-item" type="button" @click="copyCharField('account')">复制账号</button>
            </div>
          </div>
          <div class="ctx-sep"></div>
          <button class="ctx-item" type="button" @click="runCharOp('misc_unlock_account_limit', 'uid', '确认为 {char} 解除账号限制？')">解除账号限制</button>
          <button class="ctx-item" type="button" @click="runCharOp('misc_enable_lr_slot', 'cno', '确认为 {char} 开启左右槽？')">开启左右槽</button>
          <button class="ctx-item" type="button" @click="runCharOp('misc_unlock_dungeon', 'uid', '确认为 {char} 开启全图全难度？')">开启全图全难度</button>
          <button class="ctx-item" type="button" @click="runCharOp('misc_unlock_equip_level', 'cno', '确认为 {char} 取消装备等级限制？')">取消装备等级限制</button>
          <button class="ctx-item" type="button" @click="runCharOp('misc_reset_altar', 'cno', '确认为 {char} 重置祭坛次数？')">重置祭坛次数</button>
          <button class="ctx-item" type="button" @click="runCharOp('misc_max_expert', 'cno', '确认为 {char} 设置副职业满级？')">设置副职业满级</button>
        </div>

        <div class="dlg-mask" v-if="pwd.visible" @click.self="closePwd">
          <div class="dlg">
            <h3>修改密码</h3>
            <p class="dlg-sub">{{ pwd.account || pwd.uid }}  {{ pwd.uid }}</p>
            <label>新密码 <input type="password" v-model="pwd.a" autofocus></label>
            <label>确认密码 <input type="password" v-model="pwd.b" @keydown.enter="submitPwd"></label>
            <label class="dlg-check"><input type="checkbox" v-model="pwd.md5"> MD5</label>
            <div class="dlg-actions">
              <button class="btn primary" type="button" @click="submitPwd">确定</button>
              <button class="btn" type="button" @click="closePwd">取消</button>
            </div>
          </div>
        </div>
      </div>
    `,
  };

  window.PageAccount = {
    name: "page-account",
    components: { MailPanel, BackpackPanel, MailLogPanel, BatchMailPanel },
    props: ["info", "current", "focus", "pickerChars", "innerOverride"],
    emits: ["select-char", "select-account", "open", "focus-used", "inner-changed"],
    data() {
      return {
        pageActive: true,
        innerTab: this.innerOverride || "mail",
        visitedTabs: Object.assign(
          { mail: false, backpack: false, "batch-mail": false, "mail-log": false },
          { [this.innerOverride || "mail"]: true }
        ),
        innerTabs: [
          { id: "mail", title: "发送邮件" },
          { id: "backpack", title: "背包" },
          { id: "batch-mail", title: "批量邮件" },
          { id: "mail-log", title: "邮件记录" },
        ],
        panelF: null,
      };
    },
    activated() {
      this.pageActive = true;
    },
    deactivated() {
      this.pageActive = false;
    },
    watch: {
      focus: {
        immediate: true,
        handler(val) {
          if (val) this.applyFocus(val);
        },
      },
      innerOverride(val) {
        if (val && val !== this.innerTab) this.openInnerTab(val, true);
      },
      pickerChars(payload) {
        this.onCharsLoaded(payload);
      },
      "current.cno"(cno) {
        if (cno && this.pageActive && this.innerTab === "batch-mail" && this.$refs.batchMail) {
          this.$refs.batchMail.addChar(this.current);
        }
      },
    },
    methods: {
      openInnerTab(id, fromParent) {
        if (!id) return;
        this.visitedTabs[id] = true;
        this.innerTab = id;
        // 主页签栏（经典布局）要跟着内部切换走，例如邮件面板里点「去背包」
        if (!fromParent) this.$emit("inner-changed", id);
      },
      applyFocus(focus) {
        if (!focus) return;
        if (focus.innerTab) this.openInnerTab(focus.innerTab);
        this.panelF = Object.assign({}, focus);
      },
      onCharsLoaded(payload) {
        if (!payload || !this.pageActive || this.innerTab !== "batch-mail" || !this.$refs.batchMail) return;
        const account = payload.account || {};
        const characters = payload.characters || [];
        this.$refs.batchMail.addChars(
          characters.map((item) => Object.assign({}, item, { account: account.name || "" })),
          "账号 " + (account.name || account.uid)
        );
      },
    },
    template: `
      <div class="account-workspace">
        <div class="inner-tabs" v-if="!innerOverride">
          <button
            v-for="tab in innerTabs"
            :key="tab.id"
            class="inner-tab"
            :class="{ active: innerTab === tab.id }"
            type="button"
            @click="openInnerTab(tab.id)"
          >{{ tab.title }}</button>
        </div>
        <div class="account-tab-body">
          <mail-panel v-if="visitedTabs.mail" v-show="innerTab === 'mail'" :info="info" :current="current" :active="pageActive && innerTab === 'mail'" @open-inner="openInnerTab($event)"></mail-panel>
          <backpack-panel v-if="visitedTabs.backpack" v-show="innerTab === 'backpack'" :info="info" :current="current" :focus="panelF" :active="pageActive && innerTab === 'backpack'" @focus-done="$emit('focus-used')"></backpack-panel>
          <batch-mail-panel v-if="visitedTabs['batch-mail']" ref="batchMail" v-show="innerTab === 'batch-mail'" :info="info" :current="current"></batch-mail-panel>
          <mail-log-panel v-if="visitedTabs['mail-log']" v-show="innerTab === 'mail-log'" :info="info" :current="current" :active="pageActive && innerTab === 'mail-log'"></mail-log-panel>
        </div>
      </div>
    `,
  };

  window.PagePvfCache = {
    name: "page-pvf-cache",
    props: ["info"],
    emits: ["pvf-changed"],
    data() {
      return {
        loading: false,
        busyMd5: "",
        exporting: "",
        caches: [],
        currentMd5: "",
        cacheDir: "",
        keyword: "",
        useDetail: true,
        rename: { visible: false, md5: "", name: "", source: "" },
        // 异步导入：支持进度、阶段反馈与取消
        importing: false,
        importJob: { running: false, state: "", phase: "", percent: 0, message: "", error: "" },
        imp: { visible: false, path: "", encode: "big5", alias: "" },
        packs: { path: "", ready: false, npkCount: 0, message: "", loading: false },
        // 跟随登录器：默认加载登录器客户端目录的 PVF 和 ImagePacks2
        follow: { enabled: true, pvf_path: "", pvf_reason: "", busy: false },
        // PVF 炸弹检测：按服务端加载流程查 CRC / 脚本结构 / 道具表 / 技能表
        view: "cache",
        chk: { running: false, state: "", percent: 0, message: "", error: "", path: "" },
        chkItems: [],
        chkSince: 0,
        chkLevel: "",
        chkKeyword: "",
      };
    },
    computed: {
      chkFiltered() {
        const lv = this.chkLevel;
        const key = this.chkKeyword.trim().toLowerCase();
        return this.chkItems.filter((row) => {
          if (lv && row.level !== lv) return false;
          if (!key) return true;
          return [row.file, row.category, row.section, row.detail, row.item_id].join(" ").toLowerCase().indexOf(key) >= 0;
        });
      },
      chkCount() {
        const c = { fatal: 0, error: 0, warn: 0 };
        this.chkItems.forEach((row) => { if (c[row.level] !== undefined) c[row.level] += 1; });
        return c;
      },
      filtered() {
        const key = this.keyword.trim().toLowerCase();
        if (!key) return this.caches;
        return this.caches.filter((row) => {
          return [row.name, row.md5, row.pvf_path, row.file_name]
            .join(" ")
            .toLowerCase()
            .indexOf(key) >= 0;
        });
      },
      currentCache() {
        return this.caches.find((row) => row.md5 === this.currentMd5) || null;
      },
      importPercent() {
        const p = Number((this.importJob && this.importJob.percent) || 0);
        return Math.max(0, Math.min(100, Math.round(p)));
      },
    },
    mounted() {
      this.load();
      this.loadPacks();
      this.loadFollow();
      this.resumeImportPoll();
    },
    activated() {
      if (this.importing) this.resumeImportPoll();
      if (this.chk.running) this.startChkPoll();
    },
    deactivated() {
      this.stopImportPoll();
      this.stopChkPoll();
    },
    beforeUnmount() {
      this.stopImportPoll();
      this.stopChkPoll();
    },
    methods: {
      // ---------------------------------------------------------------- PVF 炸弹检测
      async startCheck(pickFile) {
        if (this.chk.running) return;
        let path = "";
        if (pickFile) {
          let picked = null;
          try {
            picked = await window.gmApi.call("pick_pvf_file");
          } catch (err) {
            U.toast("error", U.errText(err));
            return;
          }
          if (!picked || picked.cancelled || !picked.path) return;
          path = picked.path;
        } else if (!this.currentCache) {
          U.toast("warning", "还没有加载 PVF，请点「选择文件检测」");
          return;
        }
        this.view = "check";
        this.chkItems = [];
        this.chkSince = 0;
        try {
          const data = await window.gmApi.call("pvf_check_start", path);
          this.chk.path = path || (this.currentCache && this.currentCache.pvf_path) || "";
          this.applyChk(data);
          this.startChkPoll();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async cancelCheck() {
        try {
          this.applyChk(await window.gmApi.call("pvf_check_cancel"));
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      applyChk(data) {
        if (!data) return;
        this.chk.running = !!data.running;
        this.chk.state = data.state || "";
        this.chk.percent = Number(data.percent || 0);
        this.chk.message = data.message || "";
        this.chk.error = data.error || "";
        const add = data.items || [];
        if (add.length) this.chkItems = this.chkItems.concat(add);
        if (data.item_next !== undefined) this.chkSince = data.item_next;
      },
      startChkPoll() {
        this.stopChkPoll();
        const tick = async () => {
          try {
            this.applyChk(await window.gmApi.call("pvf_check_poll", this.chkSince));
          } catch (_err) {
            /* 轮询失败下次再试 */
          }
          if (this.chk.running) this._chkTimer = setTimeout(tick, 400);
          else this._chkTimer = null;
        };
        this._chkTimer = setTimeout(tick, 300);
      },
      stopChkPoll() {
        if (this._chkTimer) clearTimeout(this._chkTimer);
        this._chkTimer = null;
      },
      chkRowClass({ row }) {
        if (!row) return "";
        if (row.level === "fatal" || row.level === "error") return "crash-row";
        return "soft-row";
      },
      copyChk() {
        const lines = this.chkFiltered.map((r) => [r.level_zh, r.category, r.file, r.offset_hex, r.section, r.detail, r.impact].join("\t"));
        U.copyText(lines.join("\r\n"));
      },
      async loadFollow() {
        try {
          const st = await window.gmApi.call("get_pvf_follow");
          if (st) Object.assign(this.follow, { enabled: !!st.enabled, pvf_path: st.pvf_path || "", pvf_reason: st.pvf_reason || "" });
        } catch (_err) {
          /* 浏览器预览没有这个接口 */
        }
      },
      async toggleFollow() {
        if (this.follow.busy) return;
        this.follow.busy = true;
        try {
          const st = await window.gmApi.call("set_pvf_follow", !!this.follow.enabled);
          if (st) Object.assign(this.follow, { enabled: !!st.enabled, pvf_path: st.pvf_path || "", pvf_reason: st.pvf_reason || "" });
          const ld = st && st.load;
          if (ld && ld.importing) {
            this.importing = true;
            this.importJob = { running: true, state: "running", phase: "跟随登录器", percent: 2, message: ld.message || "正在后台解析…" };
            this.startImportPoll();
          } else if (ld && ld.pvf_loaded) {
            await this.load();
            this.$emit("pvf-changed", { loaded: true, md5: ld.md5 || "" });
          }
          if (this.follow.enabled && !this.follow.pvf_path) U.toast("warning", "登录器里还没设置客户端目录（或目录里没有 Script.pvf）");
          setTimeout(() => this.loadPacks(), 800);
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.follow.busy = false;
        }
      },
      async loadPacks() {
        try {
          const st = await window.gmApi.call("get_imagepacks_status");
          this.packs.path = (st && st.path) || "";
          this.packs.ready = !!(st && st.ready);
          this.packs.npkCount = (st && st.npk_count) || 0;
          this.packs.message = (st && st.message) || "";
        } catch (err) {
          this.packs.message = U.errText(err);
        }
      },
      /** 选客户端目录：弹出系统目录框，选中 ImagePacks2（或其所在客户端根目录）即生效。 */
      async pickPacks() {
        if (this.packs.loading) return;
        this.packs.loading = true;
        try {
          const data = await window.gmApi.call("pick_imagepacks_dir");
          if (data && data.cancelled) return;
          this.packs.path = (data && data.path) || "";
          this.packs.ready = !!(data && data.ready);
          this.packs.npkCount = (data && data.npk_count) || 0;
          this.packs.message = (data && data.message) || "";
          if (this.packs.ready) {
            U.toast("success", "已设置贴图目录，道具图标开始生效");
            window.gmItem.clearIcons();
          }
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.packs.loading = false;
        }
      },
      sizeText(bytes) {
        return U.formatSize(bytes);
      },
      md5Short(md5) {
        const text = String(md5 || "");
        return text.length > 9 ? text.slice(0, 8) + "…" : text;
      },
      fileBase(path) {
        const parts = String(path || "").split(/[\\/]/);
        return parts[parts.length - 1] || String(path || "");
      },
      encodeLabel(enc) {
        if (enc === "gbk") return "简体 GBK";
        if (enc === "auto") return "自动";
        return "繁体 Big5";
      },
      async load() {
        this.loading = true;
        try {
          const data = await window.gmApi.call("list_pvf_caches");
          this.caches = (data && data.caches) || [];
          this.currentMd5 = (data && data.current_md5) || "";
          this.cacheDir = (data && data.cache_dir) || "";
          if (data && data.load_detail !== undefined) this.useDetail = !!data.load_detail;
          this.$emit("pvf-changed", {
            loaded: !!(data && data.pvf_loaded),
            md5: this.currentMd5,
          });
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.loading = false;
        }
      },
      async toggleDetail() {
        try {
          const res = await window.gmApi.call("set_pvf_load_detail", !!this.useDetail);
          if (res && res.load_detail !== undefined) this.useDetail = !!res.load_detail;
          U.toast("success", this.useDetail ? "已开启详细属性加载（下次切换/启动生效）" : "已设为轻量模式，可加快加载速度");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async apply(row) {
        if (!row || this.busyMd5 || this.importing) return;
        const label = row.name || row.md5;
        const ok = await U.confirm("确认应用缓存「" + label + "」？\n加载后物品查询与邮件都用这份数据。", "应用缓存");
        if (!ok) return;
        this.busyMd5 = row.md5;
        try {
          const data = await window.gmApi.call("use_pvf_cache", row.md5, this.useDetail);
          this.currentMd5 = (data && data.md5) || row.md5;
          U.toast(
            "success",
            "已应用「" + ((data && data.name) || label) + "」 物品 " + ((data && data.stk_num) || 0) + " · 装备 " + ((data && data.equ_num) || 0)
          );
          await this.load();
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.busyMd5 = "";
        }
      },
      openRename(row) {
        if (!row) return;
        this.rename = { visible: true, md5: row.md5, name: row.name === "未命名" ? "" : row.name, source: row.pvf_path };
      },
      closeRename() {
        this.rename.visible = false;
      },
      async submitRename() {
        try {
          await window.gmApi.call("rename_pvf_cache", this.rename.md5, this.rename.name);
          U.toast("success", "别名已保存");
          this.closeRename();
          await this.load();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async openImport() {
        if (this.importing) return;
        let picked = null;
        try {
          picked = await window.gmApi.call("pick_pvf_file");
        } catch (err) {
          U.toast("error", U.errText(err));
          return;
        }
        if (!picked || picked.cancelled || !picked.path) return;
        const base = this.fileBase(picked.path).replace(/\.pvf$/i, "");
        this.imp = { visible: true, path: picked.path, encode: "big5", alias: base };
      },
      closeImport() {
        this.imp.visible = false;
      },
      importName() {
        return this.fileBase(this.imp.path);
      },
      stopImportPoll() {
        if (this._importTimer) {
          clearInterval(this._importTimer);
          this._importTimer = null;
        }
      },
      async resumeImportPoll() {
        try {
          const st = await window.gmApi.call("import_pvf_status");
          if (st && st.running) {
            this.importing = true;
            this.importJob = st;
            this.startImportPoll();
          }
        } catch (err) {
          // ignore initial status probe failure
        }
      },
      startImportPoll() {
        this.stopImportPoll();
        this._importTimer = setInterval(() => this.pollImportStatus(), 400);
      },
      async pollImportStatus() {
        try {
          const st = await window.gmApi.call("import_pvf_status");
          if (!st) return;
          this.importJob = st;
          if (!st.running) {
            this.stopImportPoll();
            this.importing = false;
            if (st.state === "done" && st.result) {
              const data = st.result;
              U.toast(
                "success",
                (data.reused ? "已复用现有缓存「" : "导入成功「") +
                  (data.name || "未命名") + "」 物品 " +
                  (data.stk_num || 0) + " · 装备 " + (data.equ_num || 0) +
                  (data.parse_note ? " · " + data.parse_note : "")
              );
              await this.load();
              this.$emit("pvf-changed", { loaded: !!data.pvf_loaded, md5: data.md5 || "" });
            } else if (st.state === "cancelled") {
              U.toast("warning", "已取消 PVF 导入");
            } else if (st.error) {
              U.toast("error", st.error);
            }
          }
        } catch (err) {
          this.stopImportPoll();
          this.importing = false;
          U.toast("error", U.errText(err));
        }
      },
      async submitImport() {
        const path = String(this.imp.path || "").trim();
        if (!path) {
          U.toast("warning", "请先选择 PVF 文件");
          return;
        }
        this.imp.visible = false;
        this.importing = true;
        this.importJob = { running: true, state: "running", phase: "准备导入", percent: 2, message: "正在初始化解析任务…" };
        try {
          const st = await window.gmApi.call("import_pvf_start", path, this.imp.encode, this.imp.alias || "");
          if (st) this.importJob = st;
          this.startImportPoll();
        } catch (err) {
          this.importing = false;
          this.stopImportPoll();
          U.toast("error", U.errText(err));
        }
      },
      async cancelImport() {
        try {
          const st = await window.gmApi.call("import_pvf_cancel");
          if (st) this.importJob = st;
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async exportCsv(kind) {
        if (this.exporting || !this.currentCache) return;
        this.exporting = kind;
        try {
          const res = await window.gmApi.call("export_pvf_csv", kind);
          if (res && res.cancelled) return;
          U.toast("success", (res && res.message) || ("已导出 " + ((res && res.rows) || 0) + " 条记录"));
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.exporting = "";
        }
      },
      async remove(row) {
        if (!row) return;
        if (row.loaded) {
          U.toast("warning", "该缓存正在使用中，请先切换到其它缓存再删除");
          return;
        }
        const label = row.name || row.md5;
        const ok = await U.confirm(
          "删除缓存「" + label + "」？\n会同时删除磁盘上的 " + (row.file_name || "缓存文件") + "（" + this.sizeText(row.cache_size) + "），不可恢复。",
          "删除缓存",
          "error"
        );
        if (!ok) return;
        try {
          await window.gmApi.call("delete_pvf_cache", row.md5);
          U.toast("success", "已删除缓存「" + label + "」");
          await this.load();
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async copyMd5(row) {
        try {
          await U.copyText(row.md5);
          U.toast("success", "已复制 MD5");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async copyDir() {
        if (!this.cacheDir) return;
        try {
          await U.copyText(this.cacheDir);
          U.toast("success", "已复制缓存目录");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
    },
    template: `
      <div class="ops-workspace pvf-cache-workspace">
        <div class="ops-bar pvf-top-bar">
          <span class="search-label">PVF 代码表与贴图</span>
          <span class="pvf-status-pill" :class="currentCache ? 'ok' : 'off'">
            <span class="dot" :class="currentCache ? 'on' : 'off'"></span>
            <span v-if="currentCache">当前：{{ currentCache.name || md5Short(currentCache.md5) }}</span>
            <span v-else>尚未加载缓存</span>
          </span>
          <span class="spacer"></span>
          <button class="btn ghost" type="button" :disabled="!currentCache || !!exporting" @click="exportCsv('equipment')">
            {{ exporting === 'equipment' ? '导出中…' : '导出装备 CSV' }}
          </button>
          <button class="btn ghost" type="button" :disabled="!currentCache || !!exporting" @click="exportCsv('stackable')">
            {{ exporting === 'stackable' ? '导出中…' : '导出道具 CSV' }}
          </button>
          <button class="btn ghost" type="button" :disabled="!cacheDir" @click="copyDir">复制目录</button>
          <button class="btn" type="button" :disabled="loading" @click="load">刷新</button>
          <button class="btn danger" type="button" :disabled="chk.running" @click="view === 'check' ? (view = 'cache') : (view = 'check')" title="按服务端加载流程检查 PVF，找出会让服务端起不来 / 读不出的错误并定位到文件与偏移">
            {{ view === 'check' ? '返回缓存列表' : 'PVF 炸弹检测' }}
          </button>
          <button class="btn primary" type="button" :disabled="importing" @click="openImport">
            {{ importing ? '导入中 ' + importPercent + '%' : '＋ 导入 PVF' }}
          </button>
        </div>

        <div class="pvf-progress-banner" v-if="importing">
          <div class="pvf-progress-head">
            <span class="pvf-progress-phase">{{ importJob.phase || '正在解析 PVF' }}</span>
            <span class="pvf-progress-msg">{{ importJob.message || '请稍候…' }}</span>
            <span class="spacer"></span>
            <span class="pvf-progress-pct">{{ importPercent }}%</span>
            <button class="btn mini-btn danger" type="button" @click="cancelImport">取消</button>
          </div>
          <div class="pvf-prog-track">
            <div class="pvf-prog-fill" :style="{ width: Math.max(4, importPercent) + '%' }"></div>
          </div>
        </div>

        <div class="pvf-summary-grid">
          <div class="pvf-card">
            <div class="pvf-card-head">
              <span class="pvf-card-title">当前激活代码表</span>
              <label class="pvf-detail-check" title="开启后每次启动自动加载登录器客户端目录里的 Script.pvf（登录器勾了「复制 PVF」则用复制源）和 ImagePacks2；PVF 有改动只增量解析变了的文件">
                <input type="checkbox" v-model="follow.enabled" :disabled="follow.busy" @change="toggleFollow"> 跟随登录器
              </label>
              <label class="pvf-detail-check" title="勾选后解析完整物品属性；取消可加快切换速度">
                <input type="checkbox" v-model="useDetail" @change="toggleDetail"> 加载详细属性
              </label>
            </div>
            <div class="pvf-cur-row" v-if="currentCache">
              <div class="pvf-current-main">
                <div class="pvf-current-name">
                  <span>{{ currentCache.name || currentCache.md5 }}</span>
                  <span class="pvf-chip">{{ encodeLabel(currentCache.encode) }}</span>
                  <span class="pvf-chip ok">自动加载</span>
                </div>
                <div class="pvf-current-meta" :title="currentCache.pvf_path">{{ currentCache.pvf_path || currentCache.file_name }}</div>
                <div class="pvf-current-meta" v-if="follow.enabled && follow.pvf_path" :title="follow.pvf_path">跟随登录器：{{ follow.pvf_reason }} · {{ follow.pvf_path }}</div>
              </div>
              <div class="pvf-current-stats">
                <span class="pvf-chip"><b>{{ currentCache.equ_num || 0 }}</b> 装备</span>
                <span class="pvf-chip"><b>{{ currentCache.stk_num || 0 }}</b> 物品</span>
                <span class="pvf-chip"><b>{{ sizeText(currentCache.cache_size) }}</b></span>
              </div>
            </div>
            <div class="pvf-cur-row" v-else>
              <div class="pvf-current-main">
                <div class="pvf-current-name">尚未应用任何 PVF 缓存</div>
                <div class="pvf-current-meta">点击右上「＋ 导入 PVF」解析 Script.pvf，导入后会自动写入本地缓存并立即生效</div>
              </div>
            </div>
          </div>

          <div class="pvf-card">
            <div class="pvf-card-head">
              <span class="pvf-card-title">客户端道具贴图 (ImagePacks2)</span>
              <span v-if="packs.ready" class="pvf-packs-status ok" :title="'已找到 ' + packs.npkCount + ' 个 NPK'">● 已就绪 ({{ packs.npkCount }} NPK)</span>
              <span v-else class="pvf-packs-status warn">● {{ packs.message || '未设置' }}</span>
            </div>
            <div class="pvf-packs-row">
              <span class="pvf-packs-path" :title="packs.path">{{ packs.path || '请选择客户端根目录或 ImagePacks2 文件夹' }}</span>
              <button
                class="btn"
                type="button"
                :disabled="packs.loading"
                title="选 ImagePacks2 文件夹（或客户端根目录），设置后背包 / 邮件里显示道具贴图"
                @click="pickPacks"
              >
                {{ packs.loading ? '选择中…' : '选择目录' }}
              </button>
            </div>
          </div>
        </div>

        <div class="ops-pane pvf-table-pane" v-if="view === 'check'">
          <div class="pane-head pvf-pane-head">
            <span>PVF 炸弹检测</span>
            <button class="btn primary mini-btn" type="button" :disabled="chk.running || !currentCache" @click="startCheck(false)">检测当前 PVF</button>
            <button class="btn mini-btn" type="button" :disabled="chk.running" @click="startCheck(true)">选择文件检测</button>
            <button class="btn mini-btn danger" type="button" v-if="chk.running" @click="cancelCheck">取消</button>
            <span class="pvf-chk-count" v-if="chkItems.length">
              <span class="pvf-chk-lv fatal">致命 {{ chkCount.fatal }}</span>
              <span class="pvf-chk-lv error">错误 {{ chkCount.error }}</span>
              <span class="pvf-chk-lv warn">提示 {{ chkCount.warn }}</span>
            </span>
            <span class="spacer"></span>
            <select class="pvf-chk-filter" v-model="chkLevel">
              <option value="">全部级别</option>
              <option value="fatal">只看致命</option>
              <option value="error">只看错误</option>
              <option value="warn">只看提示</option>
            </select>
            <input class="pvf-search" type="text" v-model="chkKeyword" placeholder="筛选文件 / 标签 / 说明" @keydown.enter.prevent>
            <button class="btn mini-btn" type="button" :disabled="!chkFiltered.length" @click="copyChk">复制结果</button>
          </div>
          <div class="pvf-chk-status" v-if="chk.running || chk.message || chk.error">
            <div class="pvf-prog-track" v-if="chk.running"><div class="pvf-prog-fill" :style="{ width: Math.max(4, chk.percent) + '%' }"></div></div>
            <div class="pvf-chk-msg" :class="{ bad: chk.state === 'error' || chkCount.fatal > 0 }">
              <span v-if="chk.path" class="pvf-chk-path" :title="chk.path">{{ fileBase(chk.path) }}：</span>{{ chk.error || chk.message }}
            </div>
          </div>
          <div class="pvf-chk-legend" v-if="!chk.running && !chkItems.length && !chk.message">
            按服务端源码的加载流程检查：目录树与每个文件的 CRC（不符时服务端报 CRC failed 读不出该文件）、二进制脚本 token 与字符串索引、
            启动必读列表是否存在、equipment.lst / stackable.lst 每个道具脚本（任一导入或 verify 失败，服务端直接起不来）、
            职业技能表 [required level range] 为 0。结果定位到文件名 + 字节偏移 + 所在标签。
          </div>
          <div class="ops-table">
            <gm-table :data="chkFiltered" height="100%" :row-class-name="chkRowClass" empty-text="没有结果">
              <gm-col prop="level_zh" label="级别" width="64" />
              <gm-col prop="category" label="类别" width="110" show-overflow-tooltip />
              <gm-col prop="file" label="文件" min-width="200" show-overflow-tooltip />
              <gm-col prop="offset_hex" label="偏移" width="84" />
              <gm-col prop="section" label="标签" width="140" show-overflow-tooltip />
              <gm-col prop="detail" label="问题" min-width="220" show-overflow-tooltip />
              <gm-col prop="impact" label="后果" min-width="180" show-overflow-tooltip />
            </gm-table>
          </div>
        </div>

        <div class="ops-pane pvf-table-pane" v-loading="loading" v-show="view !== 'check'">
          <div class="pane-head pvf-pane-head">
            <span>已缓存代码表</span>
            <span class="cb-count" v-if="caches.length">共 {{ filtered.length }} 份</span>
            <span class="pvf-pane-tip">双击行可切换缓存 · 导出 CSV 支持 Excel 直接打开</span>
            <span class="spacer"></span>
            <input
              class="pvf-search"
              type="text"
              v-model="keyword"
              placeholder="筛选别名 / MD5 / 路径"
              @keydown.enter.prevent
            >
          </div>
          <div class="ops-table">
            <gm-table
              :data="filtered"
              height="100%"
              highlight-current-row
              empty-text="还没有代码表缓存，点击右上「＋ 导入 PVF」开始"
              @row-dblclick="row => !row.loaded && row.exists && !busyMd5 && !importing && apply(row)"
            >
              <gm-col label="状态" width="76" align="center">
                <template #default="{ row }">
                  <span class="pvf-tag" :class="row.loaded ? 'on' : (!row.exists ? 'warn' : 'off')">
                    {{ row.loaded ? '使用中' : (!row.exists ? '缺失' : '可用') }}
                  </span>
                </template>
              </gm-col>
              <gm-col label="别名" min-width="140" show-overflow-tooltip>
                <template #default="{ row }">
                  <span class="pvf-row-name" :class="{ active: row.loaded }">{{ row.name || '未命名' }}</span>
                </template>
              </gm-col>
              <gm-col label="编码" width="76" align="center">
                <template #default="{ row }">{{ row.encode === 'gbk' ? 'GBK' : (row.encode === 'auto' ? '自动' : 'Big5') }}</template>
              </gm-col>
              <gm-col prop="equ_num" label="装备" width="76" align="right" />
              <gm-col prop="stk_num" label="物品" width="76" align="right" />
              <gm-col label="大小" width="84" align="right">
                <template #default="{ row }">{{ row.exists ? sizeText(row.cache_size) : '—' }}</template>
              </gm-col>
              <gm-col label="MD5" width="96">
                <template #default="{ row }">
                  <span class="pvf-ci-md5" title="点击复制完整 MD5" @click.stop="copyMd5(row)">{{ md5Short(row.md5) }}</span>
                </template>
              </gm-col>
              <gm-col label="导入时间" width="138" show-overflow-tooltip>
                <template #default="{ row }">{{ row.imported_text || row.create_time || '—' }}</template>
              </gm-col>
              <gm-col label="源文件" min-width="120" show-overflow-tooltip>
                <template #default="{ row }">
                  <span :title="row.pvf_path">{{ fileBase(row.pvf_path) || row.file_name }}</span>
                </template>
              </gm-col>
              <gm-col label="操作" width="172" align="center">
                <template #default="{ row }">
                  <button
                    class="btn mini-btn primary"
                    type="button"
                    :disabled="row.loaded || busyMd5 === row.md5 || importing || !row.exists"
                    @click.stop="apply(row)"
                  >{{ row.loaded ? '使用中' : (busyMd5 === row.md5 ? '加载中' : '切换') }}</button>
                  <button class="btn mini-btn" type="button" @click.stop="openRename(row)">改名</button>
                  <button class="btn mini-btn danger" type="button" :disabled="row.loaded" @click.stop="remove(row)">删除</button>
                </template>
              </gm-col>
            </gm-table>
          </div>
        </div>

        <div class="dlg-mask" v-if="rename.visible" @click.self="closeRename">
          <div class="dlg">
            <h3>缓存别名</h3>
            <p class="dlg-sub">{{ rename.source || rename.md5 }}</p>
            <label>别名 <input type="text" v-model="rename.name" placeholder="例如 86级版本 / 大转移" autofocus @keydown.enter="submitRename"></label>
            <div class="dlg-actions">
              <button class="btn primary" type="button" @click="submitRename">保存</button>
              <button class="btn" type="button" @click="closeRename">取消</button>
            </div>
          </div>
        </div>

        <div class="dlg-mask" v-if="imp.visible" @click.self="closeImport">
          <div class="dlg">
            <h3>导入 PVF 代码表</h3>
            <p class="dlg-sub" :title="imp.path">{{ importName() }}</p>
            <label>缓存别名 <input type="text" v-model="imp.alias" placeholder="例如 86级版本（留空默认文件名）" @keydown.enter="submitImport"></label>
            <div class="dlg-field">
              <span>文件编码</span>
              <label class="dlg-radio">
                <input type="radio" value="big5" v-model="imp.encode"> 繁体 (Big5)
              </label>
              <label class="dlg-radio">
                <input type="radio" value="gbk" v-model="imp.encode"> 简体 (GBK)
              </label>
              <label class="dlg-radio">
                <input type="radio" value="auto" v-model="imp.encode"> 自动检测
              </label>
            </div>
            <p class="dlg-note">后台异步解析并实时显示进度，不会卡住界面；完成后自动写入本地二进制缓存并生效。</p>
            <div class="dlg-actions">
              <button class="btn primary" type="button" @click="submitImport">开始导入</button>
              <button class="btn" type="button" @click="closeImport">取消</button>
            </div>
          </div>
        </div>
      </div>
    `,
  };

  /** 登录页：数据库连接 + 历史连接管理器。
   *  支持 IP 下拉快选、历史连接列表管理（新建/编辑/重命名/复制/删除/搜索/双击直连/右键菜单）。 */
  window.PageLogin = {
    name: "page-login",
    mixins: [window.GmUI.ctxMixin],
    props: ["info"],
    emits: ["db-connected", "db-disconnected"],
    data() {
      return {
        form: { host: "", port: 3306, user: "", password: "", remember: true, auto_login: false },
        connections: [],
        selectedConnId: "",
        searchKeyword: "",
        ipDropdownOpen: false,
        connecting: false,
        loading: false,
        statusText: "",
        editDialog: {
          visible: false,
          isNew: true,
          saving: false,
          form: { id: "", name: "", host: "", port: 3306, user: "game", password: "", note: "" },
        },
        renameDialog: {
          visible: false,
          saving: false,
          id: "",
          name: "",
        },
      };
    },
    computed: {
      connected() {
        return !!(this.info && this.info.db_connected);
      },
      locked() {
        return this.connected || this.connecting;
      },
      statusLabel() {
        return this.connected ? "已连接" : "未连接";
      },
      selectedConn() {
        if (!this.selectedConnId) return null;
        return this.connections.find((c) => c.id === this.selectedConnId) || null;
      },
      filteredConnections() {
        const kw = String(this.searchKeyword || "").trim().toLowerCase();
        if (!kw) return this.connections;
        return this.connections.filter((c) => {
          return (
            String(c.name || "").toLowerCase().indexOf(kw) !== -1 ||
            String(c.host || "").toLowerCase().indexOf(kw) !== -1 ||
            String(c.user || "").toLowerCase().indexOf(kw) !== -1 ||
            String(c.note || "").toLowerCase().indexOf(kw) !== -1 ||
            String(c.port || "").indexOf(kw) !== -1
          );
        });
      },
    },
    watch: {
      "info.db_connected"(val) {
        if (!val) this.statusText = "";
      },
    },
    mounted() {
      document.addEventListener("click", this.onDocClick);
      this.loadForm();
    },
    beforeUnmount() {
      document.removeEventListener("click", this.onDocClick);
    },
    methods: {
      onDocClick() {
        this.ipDropdownOpen = false;
      },
      async loadForm() {
        this.loading = true;
        try {
          const form = await window.gmApi.call("get_db_form");
          this.form.host = form.host || "";
          this.form.port = form.port || 3306;
          this.form.user = form.user || "";
          this.form.password = form.password || "";
          this.form.remember = form.remember !== false;
          this.form.auto_login = !!form.auto_login;
          this.connections = Array.isArray(form.connections) ? form.connections : [];
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.loading = false;
        }
      },
      toggleIpDropdown() {
        if (this.connecting) return;
        this.hideCtx();
        this.ipDropdownOpen = !this.ipDropdownOpen;
      },
      applyRowToForm(row) {
        if (!row) return;
        this.form.host = row.host || "";
        this.form.port = row.port || 3306;
        this.form.user = row.user || "";
        this.form.password = row.password || "";
      },
      pickConnection(item) {
        if (!item) return;
        this.ipDropdownOpen = false;
        if (this.connected) {
          this.connectRow(item);
          return;
        }
        this.selectedConnId = item.id || "";
        this.applyRowToForm(item);
      },
      isRowConnected(row) {
        if (!this.connected || !row) return false;
        return (
          String(row.host || "").trim().toLowerCase() === String(this.form.host || "").trim().toLowerCase() &&
          Number(row.port || 3306) === Number(this.form.port || 3306) &&
          String(row.user || "").trim().toLowerCase() === String(this.form.user || "").trim().toLowerCase()
        );
      },
      onRowClick(row) {
        if (!row) return;
        this.selectedConnId = row.id || "";
        if (!this.locked) {
          this.applyRowToForm(row);
        }
      },
      onRowDblClick(row) {
        this.connectRow(row);
      },
      onRowCtx(row, _column, event) {
        if (!row) return;
        event.preventDefault();
        this.selectedConnId = row.id || "";
        this.ipDropdownOpen = false;
        this.openCtx(event, "conn", row);
      },
      async connectRow(row) {
        this.hideCtx();
        if (!row || this.connecting) return;
        if (this.connected) {
          if (this.isRowConnected(row)) {
            U.toast("info", "当前已连接到该数据库");
            return;
          }
          const ok = await U.confirm(
            "当前已连接数据库，是否断开并切换到「" + (row.name || row.host) + "」？",
            "切换数据库"
          );
          if (!ok) return;
          try {
            await window.gmApi.call("disconnect_db");
            this.info.db_connected = false;
            this.$emit("db-disconnected");
          } catch (err) {
            U.toast("error", U.errText(err));
            return;
          }
        }
        this.selectedConnId = row.id || "";
        this.applyRowToForm(row);
        await this.connect();
      },
      connectSelected() {
        if (this.selectedConn) this.connectRow(this.selectedConn);
      },
      openNewDialog() {
        this.hideCtx();
        this.editDialog = {
          visible: true,
          isNew: true,
          saving: false,
          form: { id: "", name: "", host: "", port: 3306, user: "game", password: "", note: "" },
        };
      },
      openEditDialog(row) {
        this.hideCtx();
        if (!row) return;
        this.editDialog = {
          visible: true,
          isNew: false,
          saving: false,
          form: {
            id: row.id || "",
            name: row.name || "",
            host: row.host || "",
            port: row.port || 3306,
            user: row.user || "",
            password: row.password || "",
            note: row.note || "",
          },
        };
      },
      async saveEditDialog(andConnect) {
        if (this.editDialog.saving) return;
        const host = String(this.editDialog.form.host || "").trim();
        if (!host) {
          U.toast("warning", "请填写数据库 IP");
          return;
        }
        this.editDialog.saving = true;
        try {
          const payload = Object.assign({}, this.editDialog.form, {
            host,
            port: Number(this.editDialog.form.port || 3306),
          });
          const res = await window.gmApi.call("save_db_connection", payload);
          this.connections = (res && res.connections) || this.connections;
          const saved = res && res.connection;
          if (saved && saved.id) this.selectedConnId = saved.id;
          this.editDialog.visible = false;
          U.toast("success", this.editDialog.isNew ? "已添加连接" : "已保存连接");
          if (andConnect && saved) {
            await this.connectRow(saved);
          } else if (saved && !this.locked && this.isEditingCurrent(saved)) {
            this.applyRowToForm(saved);
          }
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.editDialog.saving = false;
        }
      },
      isEditingCurrent(saved) {
        return !this.form.host || this.selectedConnId === saved.id;
      },
      openRenameDialog(row) {
        this.hideCtx();
        if (!row) return;
        this.renameDialog = {
          visible: true,
          saving: false,
          id: row.id || "",
          name: row.name || row.host || "",
        };
      },
      async saveRenameDialog() {
        if (this.renameDialog.saving) return;
        const target = this.connections.find((c) => c.id === this.renameDialog.id);
        if (!target) {
          this.renameDialog.visible = false;
          return;
        }
        this.renameDialog.saving = true;
        try {
          const payload = Object.assign({}, target, {
            name: String(this.renameDialog.name || "").trim() || target.host,
          });
          const res = await window.gmApi.call("save_db_connection", payload);
          this.connections = (res && res.connections) || this.connections;
          this.renameDialog.visible = false;
          U.toast("success", "已重命名");
        } catch (err) {
          U.toast("error", U.errText(err));
        } finally {
          this.renameDialog.saving = false;
        }
      },
      async duplicateConnection(row) {
        this.hideCtx();
        if (!row) return;
        try {
          const payload = {
            id: "",
            name: (row.name || row.host) + " - 副本",
            host: row.host,
            port: row.port || 3306,
            user: row.user || "",
            password: row.password || "",
            note: row.note || "",
          };
          const res = await window.gmApi.call("save_db_connection", payload);
          this.connections = (res && res.connections) || this.connections;
          if (res && res.connection && res.connection.id) this.selectedConnId = res.connection.id;
          U.toast("success", "已复制连接");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      copyAddress(row) {
        this.hideCtx();
        if (!row || !row.host) return;
        const addr = row.host + (row.port && Number(row.port) !== 3306 ? ":" + row.port : "");
        try {
          U.copyText(addr);
          U.toast("success", "已复制地址：" + addr);
        } catch (_e) {
          U.toast("info", addr);
        }
      },
      async deleteConnection(row) {
        this.hideCtx();
        if (!row || !row.id) return;
        const ok = await U.confirm("确定删除连接「" + (row.name || row.host) + "」？", "删除连接");
        if (!ok) return;
        try {
          const res = await window.gmApi.call("delete_db_connection", row.id);
          this.connections = (res && res.connections) || [];
          if (this.selectedConnId === row.id) this.selectedConnId = "";
          U.toast("success", "已删除连接");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      async submit() {
        if (this.connected) {
          await this.disconnect();
          return;
        }
        await this.connect();
      },
      async connect() {
        if (this.connecting) return;
        const host = String(this.form.host || "").trim();
        if (!host) {
          U.toast("warning", "请填写数据库 IP");
          return;
        }
        this.connecting = true;
        this.statusText = "正在连接数据库...";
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
          if (result && result.password) this.form.password = result.password;
          this.statusText = (result && result.message) || "数据库连接成功";
          U.toast("success", result && result.fallback ? result.message : "数据库连接成功");
          await this.loadForm();
          this.info.db_connected = true;
          if (this.form.auto_login) await this.saveAutoLogin();
          this.$emit("db-connected");
        } catch (err) {
          this.info.db_connected = false;
          this.statusText = U.errText(err);
          U.toast("error", this.statusText);
        } finally {
          this.connecting = false;
        }
      },
      async saveAutoLogin() {
        if (this.form.auto_login) this.form.remember = true;
        try {
          await window.gmApi.call("set_db_auto_login", !!this.form.auto_login);
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
      onRememberChange() {
        if (!this.form.remember && this.form.auto_login) {
          this.form.auto_login = false;
          this.saveAutoLogin();
        }
      },
      async disconnect() {
        if (!U.requireDb(this.info)) return;
        const ok = await U.confirm("断开后当前账号/角色选择会被清空，确定断开数据库？", "断开数据库");
        if (!ok) return;
        try {
          const result = await window.gmApi.call("disconnect_db");
          this.info.db_connected = false;
          this.current && (this.current.uid = null);
          this.statusText = (result && result.message) || "数据库已断开";
          U.toast("success", this.statusText);
          this.$emit("db-disconnected");
        } catch (err) {
          U.toast("error", U.errText(err));
        }
      },
    },
    template: `
      <div class="page-login-workspace" v-loading="loading">
        <div class="page-login-form-wrap">
          <div class="page-login-head">
            <span class="login-page-title">数据库直连</span>
            <span class="page-login-state" :class="connected ? 'on' : 'off'">
              <span class="dot" :class="connected ? 'on' : 'off'"></span>
              数据库{{ statusLabel }}
            </span>
            <span class="page-login-status" v-if="statusText">{{ statusText }}</span>
          </div>

          <form class="login-bar-form page-login-form" @submit.prevent="submit">
            <div class="lf-field lf-ip">
              <label>数据库 IP / 主机</label>
              <div class="ip-combo" @click.stop>
                <input class="field field-ip-input" v-model="form.host" :disabled="locked" placeholder="127.0.0.1">
                <button
                  type="button"
                  class="ip-combo-btn"
                  :disabled="connecting"
                  title="选择历史连接"
                  @click="toggleIpDropdown"
                ></button>
                <div v-show="ipDropdownOpen && !connecting" class="ip-dropdown">
                  <div v-if="!connections.length" class="ip-dropdown-empty">暂无历史连接</div>
                  <button
                    v-for="item in connections"
                    :key="item.id || (item.host + ':' + item.port + ':' + item.user)"
                    type="button"
                    class="ip-dropdown-item"
                    :class="{ active: item.id === selectedConnId }"
                    @click="pickConnection(item)"
                  >
                    <span class="ip-dd-name">{{ item.name || item.host }}</span>
                    <span class="ip-dd-meta">{{ item.host }}:{{ item.port }} ({{ item.user || '-' }})</span>
                  </button>
                </div>
              </div>
            </div>

            <div class="lf-field lf-port">
              <label>端口</label>
              <input class="field field-port" v-model="form.port" :disabled="locked" placeholder="3306">
            </div>

            <div class="lf-field lf-user">
              <label>用户名</label>
              <input class="field field-user" v-model="form.user" :disabled="locked" placeholder="game">
            </div>

            <div class="lf-field lf-pwd">
              <label>密码</label>
              <input class="field field-pwd" type="text" v-model="form.password" :disabled="locked"
                     title="连接密码明文显示，方便单机调试时核对">
            </div>

            <div class="lf-actions">
              <label class="remember">
                <input type="checkbox" v-model="form.remember" :disabled="locked" @change="onRememberChange">
                记住密码
              </label>
              <label class="remember" title="勾选后下次启动自动用上次账号连库">
                <input type="checkbox" v-model="form.auto_login" @change="saveAutoLogin">
                自动登录
              </label>
              <button class="btn primary btn-connect" :class="{ danger: connected }" type="submit" :disabled="connecting">
                {{ connecting ? '连接中...' : (connected ? '断开数据库' : '连接数据库') }}
              </button>
            </div>
          </form>
        </div>

        <div class="page-login-conn-wrap">
          <div class="conn-mgr-toolbar">
            <div class="conn-mgr-left">
              <span class="login-page-title">连接管理器</span>
              <span class="conn-count">{{ filteredConnections.length }} / {{ connections.length }}</span>
              <button type="button" class="btn primary" @click="openNewDialog">＋ 新建连接</button>
              <button type="button" class="btn" :disabled="!selectedConn || connecting" @click="connectSelected">连接</button>
              <button type="button" class="btn" :disabled="!selectedConn" @click="openEditDialog(selectedConn)">编辑</button>
              <button type="button" class="btn danger" :disabled="!selectedConn" @click="deleteConnection(selectedConn)">删除</button>
            </div>
            <div class="conn-mgr-right">
              <input
                v-model="searchKeyword"
                type="text"
                placeholder="搜索名称 / IP / 用户名 / 备注"
                class="conn-search-input"
              >
            </div>
          </div>

          <div class="conn-table-wrap">
            <gm-table
              :data="filteredConnections"
              size="small"
              height="100%"
              highlight-current-row
              empty-text="暂无保存的连接，点击「新建连接」或成功连库后会自动记录"
              @row-click="onRowClick"
              @row-dblclick="onRowDblClick"
              @row-contextmenu="onRowCtx"
            >
              <gm-col prop="name" label="名称" min-width="150" sortable show-overflow-tooltip>
                <template #default="{ row }">
                  <span class="conn-name-cell">
                    <span class="dot" :class="isRowConnected(row) ? 'on' : 'off'"></span>
                    <span>{{ row.name || row.host }}</span>
                  </span>
                </template>
              </gm-col>
              <gm-col prop="host" label="IP / 主机" min-width="140" sortable show-overflow-tooltip />
              <gm-col prop="port" label="端口" width="76" sortable />
              <gm-col prop="user" label="用户名" width="100" sortable show-overflow-tooltip />
              <gm-col prop="note" label="备注" min-width="120" show-overflow-tooltip />
              <gm-col prop="last_used" label="最近连接" width="168" sortable show-overflow-tooltip />
              <gm-col label="操作" width="160" align="right">
                <template #default="{ row }">
                  <div class="conn-row-actions">
                    <button type="button" class="conn-act-btn primary" @click.stop="connectRow(row)">连接</button>
                    <button type="button" class="conn-act-btn" @click.stop="openEditDialog(row)">编辑</button>
                    <button type="button" class="conn-act-btn danger" @click.stop="deleteConnection(row)">删除</button>
                  </div>
                </template>
              </gm-col>
            </gm-table>
          </div>
        </div>

        <div
          v-show="ctx.visible && ctx.row"
          class="acct-ctx"
          :style="ctxStyle"
          @click.stop
        >
          <button class="ctx-item" type="button" @click="connectRow(ctx.row)">连接</button>
          <button class="ctx-item" type="button" :disabled="locked" @click="pickConnection(ctx.row)">填入表单</button>
          <div class="ctx-sep"></div>
          <button class="ctx-item" type="button" @click="openEditDialog(ctx.row)">编辑</button>
          <button class="ctx-item" type="button" @click="openRenameDialog(ctx.row)">重命名</button>
          <button class="ctx-item" type="button" @click="duplicateConnection(ctx.row)">复制连接</button>
          <button class="ctx-item" type="button" @click="copyAddress(ctx.row)">复制地址</button>
          <div class="ctx-sep"></div>
          <button class="ctx-item" type="button" @click="deleteConnection(ctx.row)">删除</button>
          <div class="ctx-sep"></div>
          <button class="ctx-item" type="button" @click="openNewDialog">新建连接</button>
        </div>

        <gm-dialog
          v-model="editDialog.visible"
          :title="editDialog.isNew ? '新建连接' : '编辑连接'"
          width="440px"
          :close-on-mask="false"
        >
          <div class="dlg-form conn-dialog-form">
            <label><span>名称</span><input type="text" v-model="editDialog.form.name" placeholder="留空则默认使用 IP"></label>
            <label><span>IP / 主机</span><input type="text" v-model="editDialog.form.host" placeholder="例如 192.168.200.131"></label>
            <label><span>端口</span><input type="text" v-model.number="editDialog.form.port" placeholder="3306"></label>
            <label><span>用户名</span><input type="text" v-model="editDialog.form.user" placeholder="game"></label>
            <label><span>密码</span><input type="text" v-model="editDialog.form.password" placeholder="明文显示，方便单机调试核对"></label>
            <label><span>备注</span><input type="text" v-model="editDialog.form.note" placeholder="可选备注信息"></label>
          </div>
          <template #footer>
            <button class="btn" type="button" @click="editDialog.visible = false">取消</button>
            <button class="btn" type="button" :disabled="editDialog.saving" @click="saveEditDialog(false)">保存</button>
            <button class="btn primary" type="button" :disabled="editDialog.saving" @click="saveEditDialog(true)">保存并连接</button>
          </template>
        </gm-dialog>

        <gm-dialog v-model="renameDialog.visible" title="重命名连接" width="380px" :close-on-mask="false">
          <div class="dlg-form">
            <label><span>名称</span><input type="text" v-model="renameDialog.name" placeholder="请输入连接名称" @keyup.enter="saveRenameDialog"></label>
          </div>
          <template #footer>
            <button class="btn" type="button" @click="renameDialog.visible = false">取消</button>
            <button class="btn primary" type="button" :disabled="renameDialog.saving" @click="saveRenameDialog">确定</button>
          </template>
        </gm-dialog>
      </div>
    `,
  };

  window.PageAbout = {
    name: "page-about",
    props: ["info"],
    template: `
      <div class="page page-about">
        <div class="about-hero">
          <div class="about-badge">GM</div>
          <div class="about-hero-text">
            <h1>{{ info.name || '定制工具' }}</h1>
            <p>定制版 DNF GM 运维工作台（Miniblink + .NET Framework 3.5 重构版），完整保留全套业务能力，绿色免安装、无需 Python 或 WebView2 运行时，原生兼容 Windows 7+。</p>
          </div>
        </div>

        <div class="about-grid">
          <section class="about-card">
            <h3>系统与架构规格</h3>
            <div class="about-kv">
              <div class="about-kv-row"><span>工具名称</span><b>{{ info.name || '定制工具' }}</b></div>
              <div class="about-kv-row"><span>核心版本</span><b>{{ info.version || 'NET 3.5' }}</b></div>
              <div class="about-kv-row"><span>作者署名</span><b>{{ info.author || '很大丶1184582324' }}</b></div>
              <div class="about-kv-row"><span>前端框架</span><b>Vue 3 + 自带轻量组件（免构建）</b></div>
              <div class="about-kv-row"><span>桌面容器</span><b>Miniblink + .NET Framework 3.5 (x86)</b></div>
              <div class="about-kv-row"><span>当前状态</span><b>{{ info.db_connected ? '数据库已连接' : '数据库未连接' }} · {{ info.pvf_loaded ? 'PVF 已加载' : 'PVF 未加载' }}</b></div>
            </div>
          </section>

          <section class="about-card">
            <h3>工作台操作提示</h3>
            <div class="about-tips">
              <div class="about-tip-item">
                <kbd>Ctrl + / - / 0</kbd>
                <span>快速放大、缩小或恢复 100% 界面缩放比例</span>
              </div>
              <div class="about-tip-item">
                <kbd>列表右键</kbd>
                <span>账号列表、角色列表、背包物品、历史连接均支持快捷右键菜单</span>
              </div>
              <div class="about-tip-item">
                <kbd>双击行</kbd>
                <span>邮件物品双击立即打开发送弹窗；连接列表双击直连；PVF 缓存双击应用</span>
              </div>
              <div class="about-tip-item">
                <kbd>收起选角栏</kbd>
                <span>在账号管理/高级编辑/角色备份页可通过顶栏按钮随时收起或拖动调整选角栏宽度</span>
              </div>
              <div class="about-tip-item">
                <kbd>深浅主题</kbd>
                <span>右上角太阳/月亮按钮支持现代扁平深色与浅色主题即时切换</span>
              </div>
            </div>
          </section>
        </div>
      </div>
    `,
  };

  window.GM_PAGE_COMPONENTS = {
    "page-login": window.PageLogin,
    "page-account": window.PageAccount,
    "page-pvf-cache": window.PagePvfCache,
    "page-about": window.PageAbout,
  };
})();
