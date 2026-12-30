<script setup vapor>
import { ref, computed, onMounted } from 'vue'
import RLink from '../../router/RLink.vue'
import { portalApi } from '../../api/index.js'
import { serverStatus, statusError, statusLoading, refreshStatus } from '../../stores/portal.js'
import { auth } from '../../stores/auth.js'
import { fmtDate, fmtBytes, fmtNum, fmtTime, copyText } from '../../utils/format.js'
import { toast } from '../../stores/toast.js'
import UiIcon from '../../components/UiIcon.vue'
import UiDialog from '../../components/UiDialog.vue'
import UiSpinner from '../../components/UiSpinner.vue'
import QqGroupCard from '../../components/QqGroupCard.vue'
import { title as letterTitle, subtitle as letterSubtitle, paragraphs as letterParagraphs } from '../../content/letter.js'

/** 信件预览：取正文开头几段原文，超出部分以省略号收尾 */
const excerpt = (() => {
  const out = []
  let n = 0
  for (const p of letterParagraphs) {
    const t = p.replace(/\*\*/g, '')
    if (n + t.length > 150) { out.push(t.slice(0, Math.max(20, 150 - n)) + '……'); break }
    out.push(t)
    n += t.length
  }
  return out
})()

const news = ref([])
const newsLoading = ref(true)
const newsError = ref('')
const current = ref(null)

const AI_DEPLOY_PROMPT = '帮我部署并启动这个docker镜像：guoshengkai/dnf60-server:full，并告诉我访问地址和GM账号。'
const copiedPrompt = ref(false)
async function copyDeployPrompt() {
  if (await copyText(AI_DEPLOY_PROMPT)) {
    copiedPrompt.value = true
    toast.success('已复制部署指令，直接发给豆包或 Workbuddy 即可！')
    setTimeout(() => { copiedPrompt.value = false }, 2200)
  }
}

const channels = computed(() => serverStatus.value?.channels || [])
const STEPS = [
  { icon: 'download', title: '下载补丁或 macOS 客户端', desc: '在「下载」页获取 Windows 在线安装器 patch.zip（或 macOS 一体化 DMG 安装包），已自动绑定本服地址。' },
  { icon: 'folder', title: '解压并选择目录', desc: '解压后运行安装器，选择本地 60 版本客户端目录；没有客户端直接选一个空目录也能全量下载。' },
  { icon: 'shieldCheck', title: 'SHA-256 校验安装', desc: '安装器从服务器拉取最新修复补丁与 DNFLauncher.exe，逐个校验哈希通过后才写入目录。' },
  { icon: 'refresh', title: '登录器增量同步', desc: '打开登录器自动比对服务器清单（默认激活 2011 国服 A12 版本），断点续传缺失或更新的资源。' },
  { icon: 'play', title: '登录进入阿拉德', desc: '输入门户注册的账号密码即可登录选频道，开启冒险；想自己开服可点击顶部「私有部署」。' },
]

function load(c) {
  const used = c.users || 0
  const max = c.maxUsers || 0
  const pct = max > 0 ? Math.min(100, (used / max) * 100) : 0
  let level = '流畅', cls = 'is-low'
  if (pct >= 85) { level = '爆满'; cls = 'is-full' } else if (pct >= 60) { level = '拥挤'; cls = 'is-high' } else if (pct >= 30) { level = '良好'; cls = 'is-mid' }
  return { pct, level, cls }
}

onMounted(async () => {
  try {
    news.value = await portalApi.news(20)
  } catch (e) {
    newsError.value = e.message
  } finally {
    newsLoading.value = false
  }
})
</script>

<template>
  <section class="hm-hero">
    <div class="hm-art" aria-hidden="true">
      <div class="hm-art__moon"></div>
      <svg class="hm-art__sky" viewBox="0 0 1600 700" preserveAspectRatio="xMidYMax slice">
        <g class="hm-art__isle" fill="#2a1a2c">
          <path d="M150 250h190l-22 20-30 8-18 38-20-26-16 44-16-40-36-16z" />
          <path d="M186 250v-42h14v-30l10-22 10 22v30h16v-20l9-16 9 16v62zM272 250v-28h12v-14l8-12 8 12v42z" />
        </g>
        <g class="hm-art__isle is-slow" fill="#24172a">
          <path d="M1270 190h150l-20 18-26 6-12 34-18-24-14 30-18-38-30-10z" />
          <path d="M1302 190v-34h12v-24l9-20 9 20v24h14v-14l8-14 8 14v48z" />
        </g>
        <path fill="#2b1826" opacity=".85" d="M0 520l120-90 70 40 140-150 90 110 80-50 130 130 150-60 110 40 140-150 80 70 90-110 150 170 100-60 150 80v260H0z" />
        <path fill="#190f1a" d="M0 590l160-80 130 50 170-110 150 130 190-40 180 60 190-130 140 90 160-80 130 60v170H0z" />
        <path fill="#0c090d" d="M0 700V610l30-50 22 44 26-70 30 74 24-38 30 56 40-30 24 36 36-60 28 58 90 30 140 14 200 8 220-10 160-24 30-62 26 50 30-86 34 90 26-46 30 56 34-78 36 84 28-40 30 46 50-30v98z" />
      </svg>
      <div class="hm-art__embers"><i v-for="n in 14" :key="n"></i></div>
    </div>
    <div class="p-container hm-hero__inner">
      <div class="hm-hero__text">
        <div class="hm-hero__eyebrow">地下城与勇士 · 国服 60 版本</div>
        <h1 class="hm-hero__title">重回阿拉德<br /><span>60版本完整服务底座</span></h1>
        <p class="hm-hero__desc">经典的六大职业、熟悉的格兰之森与天空之城。支持 2011 国服 A12 与进化之光 A5 双版本、Windows 与 macOS 客户端，全协议 JS 热更新，开源支持一句话私有部署与 AI 运维。</p>
        <div class="hm-hero__actions">
          <a href="/webplay/" class="p-btn p-btn--primary p-btn--lg"><UiIcon name="play" :size="18" /> 网页版直接玩</a>
          <RLink to="/download" class="p-btn p-btn--lg"><UiIcon name="download" :size="18" /> 下载游戏</RLink>
        </div>
        <nav class="hm-hero__links" aria-label="更多入口">
          <RLink v-if="!auth.token" to="/register"><UiIcon name="user" :size="15" /> 注册账号</RLink>
          <RLink v-else to="/me"><UiIcon name="user" :size="15" /> 个人中心</RLink>
          <RLink to="/docs"><UiIcon name="rocket" :size="15" /> 私有部署</RLink>
          <a href="https://github.com/onlyGuo/dnf-60-server" target="_blank" rel="noopener"><UiIcon name="github" :size="15" /> GitHub</a>
          <RLink to="/letter" active-class=""><UiIcon name="feather" :size="15" /> 写给勇士的一封信</RLink>
        </nav>
      </div>
      <div class="p-status-card">
        <div class="p-status-card__head">
          <span class="p-status-card__title"><i class="status-dot" :class="statusError ? 'is-off' : serverStatus ? 'is-on' : ''"></i> 服务器状态</span>
          <span v-if="serverStatus" class="p-status-card__time">服务器时间 {{ fmtTime(serverStatus.serverTime) }}</span>
          <button type="button" class="p-icon-btn" title="刷新" aria-label="刷新服务器状态" :disabled="statusLoading" @click="refreshStatus">
            <UiIcon name="refresh" :size="15" :spin="statusLoading" />
          </button>
        </div>
        <div v-if="statusError && !serverStatus" class="p-status-card__off">
          <UiIcon name="server" :size="28" />
          <div>服务器暂时无法连接</div>
          <small class="muted">{{ statusError }}</small>
        </div>
        <template v-else-if="serverStatus">
          <div class="p-status-card__grid">
            <div class="is-online"><b>{{ fmtNum(serverStatus.online) }}</b><span>人在线</span></div>
            <div><b>{{ fmtNum(serverStatus.accounts) }}</b><span>注册账号</span></div>
            <div><b>{{ fmtNum(serverStatus.characters) }}</b><span>冒险家</span></div>
            <div><b>{{ channels.length }}</b><span>频道</span></div>
          </div>
          <div class="p-status-card__vers">
            <div class="p-status-card__ver"><span>客户端版本</span><code>{{ serverStatus.manifestVersion || '—' }}</code></div>
            <div class="p-status-card__ver"><span>资源文件</span><span>{{ fmtNum(serverStatus.totalFiles) }} 个 · {{ fmtBytes(serverStatus.totalSize) }}</span></div>
          </div>
        </template>
        <div v-else class="p-status-card__off"><UiSpinner text="正在获取…" /></div>
      </div>
    </div>
  </section>

  <section class="p-section hm-realm">
    <div class="p-container">
      <header class="hm-head">
        <h2>频道状态</h2>
        <p>选择人数较少的频道，体验更流畅</p>
      </header>
      <div v-if="channels.length" class="p-channels">
        <div v-for="c in channels" :key="c.id" class="p-channel">
          <div class="p-channel__head">
            <span class="p-channel__name">{{ c.name }}<small v-if="c.type === 'pvp'" class="p-channel__pvp">决斗</small></span>
            <span v-if="c.running === false" class="p-channel__level is-off">维护中</span>
            <span v-else class="p-channel__level" :class="load(c).cls">{{ load(c).level }}</span>
          </div>
          <div class="p-channel__bar"><i :class="load(c).cls" :style="{ width: Math.max(3, load(c).pct) + '%' }"></i></div>
          <div class="p-channel__meta"><span>频道 {{ c.id }}</span><span>{{ c.users }} / {{ c.maxUsers || '∞' }}</span></div>
        </div>
      </div>
      <div v-else class="p-empty">{{ statusError ? '服务器离线，暂无频道信息' : '暂无频道信息' }}</div>
    </div>
  </section>

  <section class="p-section">
    <div class="p-container">
      <header class="hm-head">
        <h2>最新公告</h2>
      </header>
      <div v-if="newsLoading" class="p-panel p-empty"><UiSpinner text="加载中…" /></div>
      <div v-else-if="newsError" class="p-panel p-empty">{{ newsError }}</div>
      <div v-else-if="!news.length" class="p-panel p-empty">暂无公告</div>
      <div v-else class="hm-news" :class="{ 'is-single': news.length === 1 }">
        <button type="button" class="hm-feature" @click="current = news[0]">
          <span class="p-news__cat" :class="{ 'is-pinned': news[0].pinned }">{{ news[0].pinned ? '置顶' : news[0].category || '公告' }}</span>
          <span class="hm-feature__title">{{ news[0].title }}</span>
          <span class="hm-feature__text">{{ news[0].content }}</span>
          <span class="hm-feature__date">{{ fmtDate(news[0].created_at) }} <UiIcon name="arrowRight" :size="15" /></span>
        </button>
        <ul v-if="news.length > 1" class="p-news">
          <li v-for="n in news.slice(1)" :key="n.id">
            <button type="button" class="p-news__item" @click="current = n">
              <span class="p-news__cat" :class="{ 'is-pinned': n.pinned }">{{ n.pinned ? '置顶' : n.category || '公告' }}</span>
              <span class="p-news__title">{{ n.title }}</span>
              <span class="p-news__date">{{ fmtDate(n.created_at) }}</span>
            </button>
          </li>
        </ul>
      </div>
    </div>
  </section>

  <section class="p-section">
    <div class="p-container">
      <header class="hm-head">
        <h2>快速开始</h2>
      </header>
      <ol class="hm-steps">
        <li v-for="(s, i) in STEPS" :key="i">
          <span class="hm-steps__num"><UiIcon :name="s.icon" :size="22" /></span>
          <div>
            <small>0{{ i + 1 }}</small>
            <div class="hm-steps__title">{{ s.title }}</div>
            <div class="hm-steps__desc">{{ s.desc }}</div>
          </div>
        </li>
      </ol>
      <div class="hm-center"><RLink to="/download" class="p-btn p-btn--primary p-btn--lg"><UiIcon name="download" :size="17" /> 前往下载页</RLink></div>
    </div>
  </section>

  <section class="p-section p-deploy-strip">
    <div class="p-container">
      <div class="p-deploy-banner">
        <div class="p-deploy-banner__head">
          <div>
            <div class="p-deploy-banner__badges">
              <span class="p-deploy-badge is-gold"><UiIcon name="zap" :size="13" /> 零门槛极速开服</span>
              <span class="p-deploy-badge"><UiIcon name="package" :size="13" /> 内置 2.95GB 完整 A12 客户端 + 双端登录器</span>
              <a href="https://github.com/onlyGuo/dnf-60-server" target="_blank" rel="noopener" class="p-deploy-badge is-link">
                <UiIcon name="github" :size="13" /> GitHub - onlyGuo/dnf-60-server: DNF 60 服务器
              </a>
            </div>
            <h2 class="p-deploy-banner__title">想自己架设服务器？跟 <span>豆包</span> 或 <span>Workbuddy</span> 说一句话就能开服</h2>
            <p class="p-deploy-banner__desc">全量镜像 <code>guoshengkai/dnf60-server:full</code> 已打包好服务端、2011 国服 A12 完整客户端、Windows 登录器与 macOS 安装包。把下面这句话复制发给 AI 助手即可自动完成部署：</p>
          </div>
        </div>
        <div class="p-deploy-prompt" @click="copyDeployPrompt">
          <div class="p-deploy-prompt__label"><UiIcon name="bot" :size="16" /> 发送给豆包 / Workbuddy</div>
          <code class="p-deploy-prompt__text">{{ AI_DEPLOY_PROMPT }}</code>
          <button type="button" class="p-btn p-btn--primary p-deploy-prompt__btn" @click.stop="copyDeployPrompt">
            <UiIcon :name="copiedPrompt ? 'check' : 'copy'" :size="16" /> {{ copiedPrompt ? '已复制指令' : '一键复制话术' }}
          </button>
        </div>
        <div class="p-deploy-links">
          <RLink to="/docs/deploy" class="p-deploy-link" active-class=""><UiIcon name="rocket" :size="15" /><span><b>极速私有部署图文教程</b><small>一句话 AI 部署与 Docker Compose 详解</small></span><UiIcon name="arrowRight" :size="14" /></RLink>
          <RLink to="/docs/deploy#登录后台与发放装备" class="p-deploy-link" active-class=""><UiIcon name="gift" :size="15" /><span><b>登录后台与发放装备</b><small>拿 GM 账号、改公网地址、可视化发 +13 史诗</small></span><UiIcon name="arrowRight" :size="14" /></RLink>
          <RLink to="/docs/deploy#配置-mcp-用豆包直接管理-gm" class="p-deploy-link" active-class=""><UiIcon name="bot" :size="15" /><span><b>配置 MCP 用豆包直接管 GM</b><small>89 个 AI 运维工具，一句话发装备/改等级/查崩溃</small></span><UiIcon name="arrowRight" :size="14" /></RLink>
          <RLink to="/admin" class="p-deploy-link" active-class=""><UiIcon name="settings" :size="15" /><span><b>进入管理控制台 (/admin)</b><small>频道热启停 · 协议热更新 · PVF 在线编辑</small></span><UiIcon name="arrowRight" :size="14" /></RLink>
        </div>
      </div>
    </div>
  </section>

  <section class="p-section">
    <div class="p-container hm-mail">
      <RLink to="/letter" class="p-letter-card" active-class="">
        <span class="p-letter-card__stamp" aria-hidden="true">2008</span>
        <span class="p-letter-card__eyebrow"><UiIcon name="feather" :size="14" /> 一封来自开服者的信</span>
        <span class="p-letter-card__title">{{ letterTitle }}</span>
        <span class="p-letter-card__sub">{{ letterSubtitle }}</span>
        <span class="p-letter-card__excerpt">
          <span v-for="(p, i) in excerpt" :key="i">{{ p }}</span>
        </span>
        <span class="p-letter-card__more">展开信纸，读完全文 <UiIcon name="arrowRight" :size="15" /></span>
      </RLink>
      <QqGroupCard compact />
    </div>
  </section>

  <UiDialog :open="!!current" :title="current?.title" width="640px" mask-closable @close="current = null">
    <div v-if="current" class="p-news-detail">
      <div class="p-news-detail__meta">
        <span class="p-news__cat" :class="{ 'is-pinned': current.pinned }">{{ current.category || '公告' }}</span>
        <span>{{ fmtTime(current.created_at, false) }}</span>
        <span v-if="current.author">发布：{{ current.author }}</span>
      </div>
      <div class="p-news-detail__content">{{ current.content }}</div>
    </div>
  </UiDialog>
</template>
