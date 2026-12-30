<script setup vapor>
import { ref, onMounted, computed } from 'vue'
import { router } from '../../router/index.js'
import { portalApi } from '../../api/index.js'
import { fullJobName, jobName, JOB_COLORS, JOB_SHORT } from '../../utils/constants.js'
import { fmtNum, fmtSeconds } from '../../utils/format.js'
import UiIcon from '../../components/UiIcon.vue'
import UiSpinner from '../../components/UiSpinner.vue'

const TYPES = [
  { key: 'level', label: '等级榜', icon: 'star' },
  { key: 'pvp', label: '决斗榜', icon: 'sword' },
  { key: 'play', label: '在线时长榜', icon: 'clock' },
  { key: 'gold', label: '财富榜', icon: 'coin' },
]
const type = ref(TYPES.some((t) => t.key === router.current.query.type) ? router.current.query.type : 'level')
const list = ref([])
const loading = ref(false)
const error = ref('')
const top3 = computed(() => list.value.slice(0, 3))

async function load() {
  loading.value = true
  error.value = ''
  try {
    list.value = await portalApi.rank(type.value, 100)
  } catch (e) {
    error.value = e.message
    list.value = []
  } finally {
    loading.value = false
  }
}
function pick(t) {
  if (type.value === t) return
  type.value = t
  router.setQuery({ type: t })
  load()
}
onMounted(load)
</script>

<template>
  <section class="p-page-hero p-banner p-scene p-banner--rank">
    <div class="p-container">
      <span class="p-kicker">阿拉德名人堂</span>
      <h1 class="p-page-hero__title">排行榜</h1>
      <p class="p-page-hero__desc">阿拉德大陆最强的冒险家们（不含 GM 账号）。</p>
    </div>
  </section>
  <section class="p-section p-rank">
    <div class="p-container p-rank__wrap">
      <div class="p-tabs">
        <button v-for="t in TYPES" :key="t.key" type="button" class="p-tab" :class="{ 'is-active': type === t.key }" :aria-pressed="type === t.key" @click="pick(t.key)">
          <UiIcon :name="t.icon" :size="15" /> {{ t.label }}
        </button>
      </div>
      <div v-if="type === 'gold'" class="p-note">财富榜按金币排序，具体金币数不公开。</div>

      <div v-if="loading && !list.length" class="p-panel p-empty"><UiSpinner text="加载中…" /></div>
      <div v-else-if="error" class="p-panel p-empty">{{ error }} <button type="button" class="p-link" @click="load">重试</button></div>
      <div v-else-if="!list.length" class="p-panel p-empty">暂无排名数据</div>
      <template v-else>
        <div class="p-podium">
          <div v-for="(r, i) in top3" :key="r.name" class="p-podium__item" :class="'is-' + (i + 1)">
            <div class="p-podium__rank">{{ i + 1 }}</div>
            <div class="job-badge job-badge--lg" :style="{ background: JOB_COLORS[r.job] || '#666' }">{{ JOB_SHORT[r.job] || '?' }}</div>
            <div class="p-podium__who">
              <div class="p-podium__name">{{ r.name }}</div>
              <div class="p-podium__job">{{ fullJobName(r.job, r.grow_type) }} · Lv.{{ r.level }}</div>
            </div>
            <div class="p-podium__score">
              <b>{{ type === 'pvp' ? fmtNum(r.win_point) : type === 'play' ? fmtSeconds(r.play_seconds) : 'Lv.' + r.level }}</b>
              <span>{{ type === 'pvp' ? '决斗胜点' : type === 'play' ? '在线时长' : '等级' }}</span>
            </div>
          </div>
        </div>
        <div class="p-panel p-rank__panel" :class="{ 'is-loading': loading }">
          <table class="p-table p-rank-table">
            <thead>
              <tr>
                <th class="col-no">排名</th>
                <th>角色名</th>
                <th class="col-job">职业</th>
                <th class="col-lv is-right" :class="{ 'is-key': type === 'level' }">等级</th>
                <th class="col-win is-right" :class="{ 'is-key': type === 'pvp' }">决斗胜点</th>
                <th class="col-play is-right" :class="{ 'is-key': type === 'play' }">在线时长</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="(r, i) in list" :key="r.name">
                <td class="col-no"><span class="p-rank-no" :class="i < 3 ? 'is-top' + (i + 1) : ''">{{ i + 1 }}</span></td>
                <td class="p-rank-name"><b>{{ r.name }}</b><small>{{ fullJobName(r.job, r.grow_type) }}</small></td>
                <td class="col-job">
                  <span class="flex gap-8">
                    <span class="job-badge" :style="{ background: JOB_COLORS[r.job] || '#666' }">{{ JOB_SHORT[r.job] || '?' }}</span>
                    <span class="cell-stack"><span>{{ fullJobName(r.job, r.grow_type) }}</span><span v-if="r.grow_type" class="muted small">{{ jobName(r.job) }}</span></span>
                  </span>
                </td>
                <td class="col-lv is-right num" :class="{ 'is-key': type === 'level' }">Lv.{{ r.level }}</td>
                <td class="col-win is-right num" :class="{ 'is-key': type === 'pvp' }">{{ fmtNum(r.win_point) }}</td>
                <td class="col-play is-right num" :class="{ 'is-key': type === 'play' }">{{ fmtSeconds(r.play_seconds) }}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </template>
    </div>
  </section>
</template>
