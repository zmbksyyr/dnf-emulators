<script setup>
import { ref } from 'vue';
import { ChevronLeft, ChevronRight } from '@lucide/vue';
import { Pagination, PaginationFirst, PaginationLast, PaginationNext, PaginationPrevious, VbenButton } from '@vben-core/shadcn-ui';

const props = defineProps({
  label:String, total:Number, size:Number, page:Number, change:Function,
  compact:Boolean, edges:Boolean, cleared:Boolean, showCount:Boolean, adjacent:Boolean,
  prefix:String, prevSuffix:String,
});
const input = ref(null);
const control = suffix => props.prefix ? props.prefix + '-' + suffix : undefined;

// 物品与邮件保留显式跳转。普通列表失焦或按回车即可翻页。
function jump() {
  const field = input.value;
  if (!field || field.disabled) return;
  if (props.edges && !field.reportValidity()) return;
  const next = Math.min(Number(field.max), Math.max(1, Math.trunc(field.valueAsNumber || 1)));
  field.value = next;
  if (next !== props.page) props.change(next);
}
</script>

<template>
  <span v-if="showCount" class="gm-paged-count">{{ cleared ? '' : '共 ' + total.toLocaleString('zh-CN') + ' 条' }}</span>
  <Pagination v-slot="{ pageCount }" as="div" class="gm-ui-pages" :class="{ 'gm-catalog-pager':edges }"
    :page="page" :items-per-page="size" :total="total" :disabled="cleared" @update:page="change">
    <PaginationFirst v-if="edges" as-child class="gm-page-edge" aria-label="首页">首页</PaginationFirst>
    <PaginationPrevious as-child :id="control(prevSuffix)" :class="control(prevSuffix)"
      :aria-label="compact ? label+'上一页' : '上一页'">
      <ChevronLeft v-if="compact" :size="16" /><template v-else>上一页</template>
    </PaginationPrevious>
    <span v-if="adjacent" :id="control('page')" role="status">第 {{ page }} 页</span>
    <template v-else>
      <input ref="input" type="number" data-no-slider min="1" step="1" inputmode="numeric" required
        :id="control('page-input')" :max="pageCount" :value="cleared ? '' : page"
        :disabled="cleared || pageCount === 1" :aria-label="label+'页码'"
        @focus="$event.target.select()" @change="!edges && jump()" @keydown.enter.prevent="jump" />
      <span :id="control('page')" :class="control('page')" role="status"
        :aria-label="cleared ? undefined : '第 '+page+' 页，共 '+pageCount+' 页'">{{ cleared ? '' : '/ '+pageCount+(edges ? ' 页' : '') }}</span>
      <VbenButton v-if="edges" type="button" variant="outline" size="sm" :disabled="pageCount === 1" @click="jump">跳转</VbenButton>
    </template>
    <PaginationNext as-child :id="control('next')" :class="control('next')"
      :aria-label="compact ? label+'下一页' : '下一页'">
      <ChevronRight v-if="compact" :size="16" /><template v-else>下一页</template>
    </PaginationNext>
    <PaginationLast v-if="edges" as-child class="gm-page-edge" aria-label="末页">末页</PaginationLast>
  </Pagination>
</template>
