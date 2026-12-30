<script setup vapor>
import { ref, reactive, computed, onMounted, onBeforeUnmount, nextTick } from 'vue'
import { serverApi } from '../../api/index.js'
import { router } from '../../router/index.js'
import { toast } from '../../stores/toast.js'
import { confirm } from '../../stores/dialogs.js'
import { fmtTime, fmtAgo, copyText } from '../../utils/format.js'
import { HOST_MODES, checkHost, checkPort, checkWebUrl, deriveWebUrl } from '../../utils/net.js'
import UiCard from '../../components/UiCard.vue'
import UiButton from '../../components/UiButton.vue'
import UiTag from '../../components/UiTag.vue'
import UiIcon from '../../components/UiIcon.vue'
import UiSpinner from '../../components/UiSpinner.vue'
import UiFormItem from '../../components/UiFormItem.vue'
import UiInput from '../../components/UiInput.vue'
import UiRadioCards from '../../components/UiRadioCards.vue'

const s = ref(null)
const loading = ref(false)
const error = ref('')
const resolving = ref(false)
const channels = ref([])
const rates = ref({ dropRate: 1, rarityRate: 1 })

async function load() {
  loading.value = true
  try {
    const [st, ch, dr] = await Promise.all([
      serverApi.settings({ silent: !!s.value }),
      serverApi.channels({ silent: true }).catch(() => []),
      serverApi.dropRates({ silent: true }).catch(() => ({ dropRate: 1, rarityRate: 1 })),
    ])
    s.value = st
    channels.value = ch || []
    rates.value = dr || { dropRate: 1, rarityRate: 1 }
    error.value = ''
  } catch (e) {
    error.value = e.message
  } finally {
    loading.value = false
  }
}
onMounted(load)

const isDdns = computed(() => s.value?.publicHostMode === 'ddns')
const ddnsChannels = computed(() => channels.value.filter((c) => c.hostMode === 'ddns'))
const ro = computed(() => s.value?.readonly || {})
const usages = computed(() => {
  const v = s.value
  if (!v) return []
  const ip = v.publicIp || ''
  const web = v.effectiveWebUrl || ''
  return [
    { k: '网关下发的频道 IP', d: '0x12 频道列表 char ip[16]（频道未设置地址覆盖时）', v: ip },
    { k: '登录器启动参数 host', d: '/api/launcher/login 返回的 99?host?端口?…', v: ip },
    { k: '补丁包 server.ini url', d: 'patch.zip / patch-full.zip 中的服务器地址', v: web },
    { k: '补丁包 server.ini host', d: '游戏连接地址', v: ip },
    { k: 'MCP 端点', d: 'AI Agent 接入地址', v: web ? web + '/mcp' : '' },
    { k: '门户注册页', d: '登录器「注册账号」打开的地址', v: web ? web + '/register' : '' },
  ]
})
const readonlyRows = computed(() => [
  { k: '网关端口', key: 'dnf.bridge.ports', v: (ro.value.bridgePorts || []).join(', ') },
  { k: '登录器使用的网关端口', key: '有 7001 用 7001，否则第一个', v: ro.value.loginBridgePort },
  { k: 'UDP', key: 'dnf.udp.enabled / port', v: ro.value.udpEnabled ? '已启用 · 端口 ' + ro.value.udpPort : '未启用' },
  { k: '绑定地址', key: 'dnf.bind-host', v: ro.value.bindHost },
  { k: 'Web 实际监听端口', key: 'server.port', v: ro.value.httpPort },
])

async function resolveNow() {
  resolving.value = true
  try {
    const r = await serverApi.resolve()
    const errs = (r.resolutions || []).filter((x) => x.error)
    if (r.error) toast.warning('服务器域名' + r.error)
    else if (errs.length) toast.warning(errs.length + ' 个频道域名解析失败')
    else toast.success(r.resolutions?.length ? '已解析 ' + r.resolutions.length + ' 个域名，对外 IP ' + (r.ip || '—') : '没有需要解析的域名，对外 IP ' + (r.ip || '—'))
    load()
  } finally {
    resolving.value = false
  }
}
async function copy(v) {
  if (v && (await copyText(String(v)))) toast.success('已复制')
}

// ---------------- 编辑 ----------------
const MODE_OPTIONS = [
  { value: 'fixed', label: '固定 IP', icon: 'server', desc: '公网或内网的固定 IPv4，客户端直接连接这个地址' },
  { value: 'ddns', label: 'DDNS 域名', icon: 'globe', desc: '动态域名，服务端每 60 秒解析为 IPv4 下发给客户端' },
]
const f = reactive({ open: false, saving: false, serverName: '', mode: 'fixed', value: '', webPort: 8080, webUrl: '', formError: '' })
const err = reactive({ serverName: '', value: '', webPort: '', webUrl: '' })
function openEdit() {
  const v = s.value
  if (!v) return
  Object.assign(f, { open: true, saving: false, serverName: v.serverName || '', mode: v.publicHostMode || 'fixed', value: v.publicHostValue || '', webPort: v.webPort ?? 8080, webUrl: v.webUrl || '', formError: '' })
  Object.keys(err).forEach((k) => (err[k] = ''))
}
const derived = computed(() => (checkHost(f.mode, f.value) ? '' : deriveWebUrl(f.value, f.webPort)))
function validate() {
  const name = f.serverName.trim()
  err.serverName = !name ? '请输入服务器名称' : name.length > 64 ? '不超过 64 个字符' : ''
  err.value = checkHost(f.mode, f.value)
  err.webPort = checkPort(f.webPort)
  err.webUrl = checkWebUrl(f.webUrl)
  return !Object.values(err).some(Boolean)
}
async function save() {
  f.formError = ''
  if (!validate()) return
  const v = s.value
  const body = {}
  if (f.serverName.trim() !== v.serverName) body.serverName = f.serverName.trim()
  if (f.mode !== v.publicHostMode) body.publicHostMode = f.mode
  if (f.value.trim() !== v.publicHostValue) body.publicHostValue = f.value.trim()
  if (f.webPort !== v.webPort) body.webPort = f.webPort
  const url = f.webUrl.trim().replace(/\/+$/, '')
  if (url !== (v.webUrl || '')) body.webUrl = url
  if (!Object.keys(body).length) { f.open = false; toast.info('没有修改'); return }
  const addrChanged = body.publicHostMode !== undefined || body.publicHostValue !== undefined
  const webChanged = addrChanged || body.webPort !== undefined || body.webUrl !== undefined
  const lines = []
  if (addrChanged) lines.push('· 对外地址改为「' + HOST_MODES[f.mode] + '：' + f.value.trim() + '」，网关下发的频道 IP 与登录器启动参数立即使用新地址；已在线的玩家不受影响，下次登录时生效。')
  if (webChanged) lines.push('· 对外 Web 地址为 ' + (url || derived.value) + '，门户下载的补丁包（server.ini / launcher.ini）与 MCP 端点同步更新；已安装的登录器仍使用 launcher.ini 中的旧地址。')
  if (body.serverName !== undefined) lines.push('· 服务器名称在门户、登录器和新下载的补丁包中显示为「' + body.serverName + '」。')
  if (!(await confirm({ title: '保存服务器设置', message: '保存后立即生效：\n' + lines.join('\n'), confirmText: '保存并生效' }))) return
  f.saving = true
  try {
    const r = await serverApi.saveSettings(body)
    s.value = r
    f.open = false
    toast.success('服务器设置已保存：客户端下次登录生效，补丁包地址已同步更新', 4000)
    if (r.ddns?.error) toast.warning('域名' + r.ddns.error, 6000)
    load()
  } catch (e) {
    f.formError = e.message
  } finally {
    f.saving = false
  }
}

// ---------------- 全局掉落倍率 ----------------
const rf = reactive({ open: false, saving: false, dropRate: 1, rarityRate: 1, formError: '' })
function openRateEdit() {
  Object.assign(rf, { open: true, saving: false, dropRate: rates.value?.dropRate ?? 1, rarityRate: rates.value?.rarityRate ?? 1, formError: '' })
}
async function saveRates() {
  rf.formError = ''
  const d = Number(rf.dropRate)
  const r = Number(rf.rarityRate)
  if (!Number.isFinite(d) || d < 0 || d > 1000) { rf.formError = '掉落倍率范围 0 ~ 1000'; return }
  if (!Number.isFinite(r) || r < 0.01 || r > 1000) { rf.formError = '稀有度倍率范围 0.01 ~ 1000'; return }
  rf.saving = true
  try {
    rates.value = await serverApi.saveDropRates({ dropRate: d, rarityRate: r })
    rf.open = false
    toast.success('全局掉落倍率已保存并立即生效')
  } catch (e) {
    rf.formError = e.message
  } finally {
    rf.saving = false
  }
}

// ---------------- 页内导航与编辑区 ----------------
const SECTIONS = [
  { id: 'srv-overview', label: '概览', icon: 'server' },
  { id: 'srv-basic', label: '基本设置', icon: 'settings' },
  { id: 'srv-dns', label: 'DDNS 状态', icon: 'globe' },
  { id: 'srv-use', label: '地址用途', icon: 'link' },
  { id: 'srv-rates', label: '掉落倍率', icon: 'sparkles' },
  { id: 'srv-boot', label: '启动参数', icon: 'lock' },
]
const activeSection = ref(SECTIONS[0].id)
function jump(id) {
  document.getElementById(id)?.scrollIntoView({ behavior: 'smooth', block: 'start' })
  activeSection.value = id
}
function onScroll() {
  let cur = SECTIONS[0].id
  for (const x of SECTIONS) {
    const el = document.getElementById(x.id)
    if (el && el.getBoundingClientRect().top <= 160) cur = x.id
  }
  // 页面滚到底时，末尾较短的分区也能高亮（保留刚点击的分区）
  const atBottom = window.innerHeight + window.scrollY >= document.documentElement.scrollHeight - 2
  if (atBottom && window.scrollY > 0) {
    const i = SECTIONS.findIndex((x) => x.id === activeSection.value)
    if (i > SECTIONS.findIndex((x) => x.id === cur)) return
    cur = SECTIONS[SECTIONS.length - 1].id
  }
  activeSection.value = cur
}
function editBasic() {
  if (!f.open) openEdit()
  nextTick(() => jump('srv-basic'))
}
function editRates() {
  if (!rf.open) openRateEdit()
  nextTick(() => jump('srv-rates'))
}
const dirty = computed(() => {
  const v = s.value
  if (!f.open || !v) return false
  return f.serverName.trim() !== v.serverName || f.mode !== v.publicHostMode || f.value.trim() !== v.publicHostValue ||
    f.webPort !== v.webPort || f.webUrl.trim().replace(/\/+$/, '') !== (v.webUrl || '')
})
const ratesDirty = computed(() => rf.open && (Number(rf.dropRate) !== Number(rates.value?.dropRate ?? 1) || Number(rf.rarityRate) !== Number(rates.value?.rarityRate ?? 1)))
const offLeave = router.addLeaveGuard(async () => !(dirty.value || ratesDirty.value) ||
  (await confirm({ title: '离开页面', message: '服务器配置有未保存的修改，离开后将丢失。', danger: true, confirmText: '离开' })))
window.addEventListener('scroll', onScroll, { passive: true })
onBeforeUnmount(() => {
  offLeave()
  window.removeEventListener('scroll', onScroll)
})
</script>



<template>
  <header id="srv-overview" class="sx-hero srv-section">
    <div class="page-head">
      <div class="page-head__main">
        <div class="sx-kicker">SERVER · 服务器</div>
        <div class="page-title">服务器配置</div>
        <div class="page-desc">服务器名称、对外地址与对外 Web 地址保存在数据库中，修改后立即生效，无需重启。</div>
      </div>
      <div class="page-actions">
        <UiButton icon="refresh" :loading="loading" @click="load">刷新</UiButton>
        <UiButton type="primary" icon="edit" :disabled="!s" @click="editBasic">编辑设置</UiButton>
      </div>
    </div>
    <div v-if="s" class="sx-tiles srv-hero">
      <div class="srv-hero__item is-name">
        <span class="srv-hero__label">服务器名称</span>
        <b class="srv-hero__name">{{ s.serverName }}</b>
        <span class="small sx-dim">最后修改 {{ s.updatedBy || '—' }} · {{ fmtTime(s.updatedAt) }}</span>
      </div>
      <div class="srv-hero__item">
        <span class="srv-hero__label">对外地址 <UiTag :type="isDdns ? 'info' : 'primary'" size="sm">{{ HOST_MODES[s.publicHostMode] || s.publicHostMode }}</UiTag></span>
        <b class="mono srv-hero__value" :class="{ 'danger-text': !s.publicIp }">{{ s.publicIp || '尚未解析成功' }}</b>
        <span class="small mono sx-dim">{{ s.publicHostValue }}</span>
      </div>
      <div class="srv-hero__item">
        <span class="srv-hero__label">对外 Web 地址</span>
        <a class="mono srv-hero__value" :href="s.effectiveWebUrl" target="_blank" rel="noopener">{{ s.effectiveWebUrl }}</a>
        <span class="small sx-dim">{{ s.webUrl ? '手动设置' : '自动推导（留空时 = http://对外地址:Web 端口）' }}</span>
      </div>
    </div>
  </header>

  <div v-if="!s && loading" class="ui-card" style="padding: 60px; text-align: center"><UiSpinner text="正在加载…" /></div>
  <div v-else-if="!s && error" class="notice notice--danger"><UiIcon name="alert" :size="16" /><span>服务器设置加载失败：{{ error }}</span></div>
  <div v-else-if="s" class="srv-layout">
    <nav class="srv-nav" aria-label="页内导航">
      <button v-for="x in SECTIONS" :key="x.id" type="button" class="srv-nav__item" :class="{ 'is-active': activeSection === x.id }" @click="jump(x.id)">
        <UiIcon :name="x.icon" :size="15" />
        <span>{{ x.label }}</span>
        <i v-if="(x.id === 'srv-basic' && dirty) || (x.id === 'srv-rates' && ratesDirty)" class="status-dot is-warn" title="有未保存的修改"></i>
      </button>
    </nav>

    <div class="srv-main">
      <section id="srv-basic" class="srv-section ui-card" :class="{ 'is-editing': f.open }">
        <header class="srv-head">
          <div class="srv-head__main">
            <h2>基本设置</h2>
            <p>{{ f.open ? '修改后点击下方「保存」，确认后立即生效。' : '服务器名称与玩家访问本服使用的地址。' }}</p>
          </div>
          <UiButton v-if="!f.open" size="sm" icon="edit" @click="editBasic">编辑</UiButton>
          <UiTag v-else type="warning" size="sm">编辑中</UiTag>
        </header>

        <div v-if="!f.open" class="srv-body">
          <table class="kv-table srv-kv">
            <tbody>
              <tr><th>服务器名称</th><td>{{ s.serverName }}</td></tr>
              <tr><th>对外地址模式</th><td>{{ HOST_MODES[s.publicHostMode] || s.publicHostMode }}</td></tr>
              <tr><th>对外地址</th><td><span class="mono">{{ s.publicHostValue }}</span> <button type="button" class="ui-link-btn" @click="copy(s.publicHostValue)">复制</button></td></tr>
              <tr><th>对外 IPv4</th><td class="mono">
                <span v-if="s.publicIp">{{ s.publicIp }}</span><span v-else class="danger-text">尚未解析成功，客户端无法连接</span>
              </td></tr>
              <tr><th>Web 端口</th><td><span class="mono">{{ s.webPort }}</span> <span class="muted small">（只用于拼接默认 Web 地址）</span></td></tr>
              <tr><th>对外 Web 地址</th><td>
                <span v-if="s.webUrl" class="mono">{{ s.webUrl }}</span>
                <span v-else><span class="muted">留空，自动：</span><span class="mono">{{ s.effectiveWebUrl }}</span></span>
              </td></tr>
              <tr><th>最后修改</th><td>{{ s.updatedBy || '—' }} <span class="muted">· {{ fmtTime(s.updatedAt) }}</span></td></tr>
            </tbody>
          </table>
        </div>

        <template v-else>
          <div class="srv-body srv-form">
            <UiFormItem label="服务器名称" required :error="err.serverName" hint="在门户、登录器与补丁包 server.ini 中显示">
              <UiInput v-model="f.serverName" maxlength="64" :invalid="!!err.serverName" />
            </UiFormItem>
            <UiFormItem label="对外地址模式" required>
              <UiRadioCards v-model="f.mode" :options="MODE_OPTIONS" />
            </UiFormItem>
            <UiFormItem :label="f.mode === 'ddns' ? '域名' : 'IPv4 地址'" required :error="err.value"
              :hint="f.mode === 'ddns' ? '例如 dnf.example.com；保存后立即解析一次' : '例如 192.168.1.10（局域网）或公网 IP；给外网玩家请填写公网地址'">
              <UiInput v-model="f.value" mono :placeholder="f.mode === 'ddns' ? 'dnf.example.com' : '192.168.1.10'" :invalid="!!err.value" @blur="err.value = checkHost(f.mode, f.value)" />
            </UiFormItem>
            <div class="form-grid form-grid--2">
              <UiFormItem label="Web 端口" required :error="err.webPort" hint="仅用于拼接默认 Web 地址，不改监听端口">
                <UiInput v-model="f.webPort" number type="number" min="1" max="65535" :invalid="!!err.webPort" />
              </UiFormItem>
              <UiFormItem label="对外 Web 地址" :error="err.webUrl" :hint="'留空时自动为 ' + (derived || 'http://对外地址:端口')">
                <UiInput v-model="f.webUrl" mono clearable :placeholder="derived || 'http://dnf.example.com:8080'" :invalid="!!err.webUrl" />
              </UiFormItem>
            </div>
            <div class="notice notice--info">
              <UiIcon name="info" :size="16" />
              <div>保存后立即生效：网关下发的频道 IP、登录器启动参数使用新的对外地址（已在线的玩家下次登录生效）；门户下载的补丁包 <code>server.ini</code> 与 MCP 端点使用新的对外 Web 地址。使用反向代理或 HTTPS 时请填写完整的对外 Web 地址。</div>
            </div>
            <div v-if="f.formError" class="notice notice--danger mt-12"><UiIcon name="alert" :size="16" /><span>{{ f.formError }}</span></div>
          </div>
          <footer class="srv-savebar">
            <span class="srv-savebar__state" :class="{ 'is-dirty': dirty }">{{ dirty ? '● 有未保存的修改' : '尚未修改' }}</span>
            <UiButton @click="f.open = false">取消</UiButton>
            <UiButton type="primary" icon="save" :loading="f.saving" @click="save">保存</UiButton>
          </footer>
        </template>
      </section>

      <section id="srv-dns" class="srv-section ui-card">
        <header class="srv-head">
          <div class="srv-head__main">
            <h2>DDNS 状态</h2>
            <p>「立即解析」会同时解析服务器与各频道用到的全部域名。</p>
          </div>
          <UiButton size="sm" icon="refresh" :loading="resolving" @click="resolveNow">立即解析</UiButton>
        </header>
        <div class="srv-body">
          <template v-if="isDdns && s.ddns">
            <div class="srv-ddns" :class="{ 'is-error': s.ddns.error }">
              <div class="srv-ddns__host mono">{{ s.ddns.host }}</div>
              <div class="srv-ddns__ip">
                <UiIcon name="arrowRight" :size="14" class="muted" />
                <b class="mono">{{ s.ddns.ip || '—' }}</b>
                <UiTag v-if="s.ddns.error" type="danger" size="sm">解析失败</UiTag>
                <UiTag v-else-if="s.ddns.ip" type="success" size="sm">正常</UiTag>
              </div>
            </div>
            <table class="kv-table mt-8">
              <tbody>
                <tr><th>上次成功解析</th><td>{{ s.ddns.resolvedAt ? fmtTime(s.ddns.resolvedAt) + '（' + fmtAgo(s.ddns.resolvedAt) + '）' : '从未成功' }}</td></tr>
                <tr v-if="s.ddns.error"><th>错误</th><td class="danger-text">{{ s.ddns.error }}<div class="muted small">{{ fmtTime(s.ddns.errorAt) }}{{ s.ddns.ip ? '，继续使用上次结果 ' + s.ddns.ip : '' }}</div></td></tr>
              </tbody>
            </table>
          </template>
          <div v-else-if="isDdns" class="muted">域名尚未解析，点击「立即解析」。</div>
          <div v-else class="srv-ddns-off">
            <UiIcon name="checkCircle" :size="18" class="success-text" />
            <div>
              <div>当前为固定 IP 模式，不需要域名解析。</div>
              <div class="muted small mt-8">切换到 DDNS 后，服务端每 60 秒把域名解析为 IPv4，解析失败时沿用上次结果并在实时日志中告警。</div>
            </div>
          </div>
          <div v-if="ddnsChannels.length" class="mt-16">
            <div class="form-section">频道地址覆盖（DDNS）</div>
            <div v-for="c in ddnsChannels" :key="c.id" class="srv-chan-dns">
              <span class="mono">#{{ c.id }}</span><span>{{ c.name }}</span><span class="mono muted">{{ c.hostValue }}</span>
              <span class="mono right" :class="{ 'danger-text': !c.host }">{{ c.host || '未解析' }}</span>
            </div>
          </div>
          <div class="muted small mt-12">Java 自带约 30 秒 DNS 缓存，记录变化后最多约 90 秒生效。</div>
        </div>
      </section>

      <section id="srv-use" class="srv-section ui-card">
        <header class="srv-head">
          <div class="srv-head__main">
            <h2>地址用途</h2>
            <p>以下位置使用当前设置，点击值可复制。</p>
          </div>
          <UiButton size="sm" icon="radio" @click="router.push('/admin/channels')">频道管理</UiButton>
          <UiButton size="sm" icon="bot" @click="router.push('/admin/mcp')">MCP 接入</UiButton>
        </header>
        <div class="srv-rows">
          <div v-for="u in usages" :key="u.k" class="srv-row">
            <div class="srv-row__key"><div>{{ u.k }}</div><div class="muted small">{{ u.d }}</div></div>
            <div class="srv-row__val mono"><span v-if="u.v" class="copyable" title="点击复制" @click="copy(u.v)">{{ u.v }}</span><span v-else class="danger-text">—</span></div>
          </div>
        </div>
      </section>

      <section id="srv-rates" class="srv-section ui-card" :class="{ 'is-editing': rf.open }">
        <header class="srv-head">
          <div class="srv-head__main">
            <h2>全局掉落倍率</h2>
            <p>立即生效 · 账号倍率优先</p>
          </div>
          <UiButton v-if="!rf.open" size="sm" icon="edit" @click="editRates">调整</UiButton>
          <UiTag v-else type="warning" size="sm">编辑中</UiTag>
        </header>

        <div v-if="!rf.open" class="srv-body">
          <div class="srv-rates">
            <div class="srv-rate"><span>全局掉落倍率</span><b class="mono">x{{ rates.dropRate }}</b><small>影响掉落触发几率，封顶 100%</small></div>
            <div class="srv-rate"><span>全局稀有度倍率</span><b class="mono">x{{ rates.rarityRate }}</b><small>放大紫/粉/史诗权重并重新归一化</small></div>
          </div>
          <div class="muted small mt-12">账号管理中单独设置的倍率<b>高于</b>全局倍率；留空则自动跟随全局。作用于深渊派对、普通/Boss 掉落与通关翻牌。</div>
          <div class="muted small mt-8">持久化到 <code>server_kv['drop.rates']</code>，脚本中可通过 <code>require('drops').effectiveRates(s)</code> 实时读取。</div>
        </div>

        <template v-else>
          <div class="srv-body srv-form">
            <div class="form-grid form-grid--2">
              <UiFormItem label="掉落倍率" required hint="0 ~ 1000，默认 1">
                <UiInput v-model="rf.dropRate" number type="number" min="0" max="1000" step="0.1" />
              </UiFormItem>
              <UiFormItem label="稀有度倍率" required hint="0.01 ~ 1000，默认 1">
                <UiInput v-model="rf.rarityRate" number type="number" min="0.01" max="1000" step="0.1" />
              </UiFormItem>
            </div>
            <div class="notice notice--info">
              <UiIcon name="info" :size="16" />
              <div>保存后立即对下一次击杀生效，无需重启。若某个账号在「账号管理」里设置了独立倍率，将优先使用该账号的倍率。</div>
            </div>
            <div v-if="rf.formError" class="notice notice--danger mt-12"><UiIcon name="alert" :size="16" /><span>{{ rf.formError }}</span></div>
          </div>
          <footer class="srv-savebar">
            <span class="srv-savebar__state" :class="{ 'is-dirty': ratesDirty }">{{ ratesDirty ? '● 有未保存的修改' : '尚未修改' }}</span>
            <UiButton @click="rf.open = false">取消</UiButton>
            <UiButton type="primary" icon="save" :loading="rf.saving" @click="saveRates">保存并生效</UiButton>
          </footer>
        </template>
      </section>

      <section id="srv-boot" class="srv-section ui-card">
        <header class="srv-head">
          <div class="srv-head__main">
            <h2>启动参数</h2>
            <p>{{ ro.note || '以下项目在 application.yml 中配置，修改后重启生效' }}。控制台不能修改这些项目。</p>
          </div>
          <UiTag size="sm" type="warning">只读 · 需重启</UiTag>
        </header>
        <div class="srv-rows">
          <div v-for="r in readonlyRows" :key="r.k" class="srv-row">
            <div class="srv-row__key"><div>{{ r.k }}</div><div class="muted small mono">{{ r.key }}</div></div>
            <div class="srv-row__val mono">{{ r.v ?? '—' }}</div>
          </div>
        </div>
      </section>
    </div>
  </div>
</template>
