<script setup vapor>
import RLink from '../../router/RLink.vue'
import { router } from '../../router/index.js'
</script>

<template>
  <section class="p-section p-scene p-404-page">
    <div class="p-container p-404">
      <div class="p-404__code">404</div>
      <h1 class="p-404__title">页面不存在</h1>
      <p>你要找的页面不存在，可能已被移动或删除。</p>
      <div class="p-404__actions">
        <RLink to="/" class="p-btn p-btn--primary">返回首页</RLink>
        <button type="button" class="p-btn" @click="router.back()">返回上一页</button>
      </div>
      <nav class="p-404__links" aria-label="常用页面">
        <RLink to="/download">下载</RLink>
        <RLink to="/rank">排行榜</RLink>
        <RLink to="/docs">私有部署</RLink>
      </nav>
    </div>
  </section>
</template>
