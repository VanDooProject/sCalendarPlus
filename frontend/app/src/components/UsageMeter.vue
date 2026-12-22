<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'

/** How much of a plan limit is used: the numbers as text and a bar (`max` null = unlimited). */
const props = defineProps<{
  label: string
  /** Null: only the limit is known. */
  used: number | null
  max: number | null
  /** `data-testid` of the numbers. */
  numbersTestid?: string
}>()

const { t, n } = useI18n()

const numbers = computed(() => {
  if (props.max === null) return t('usage.unlimited', { used: n(props.used ?? 0) })
  return props.used === null
    ? t('paywall.max', { max: n(props.max) })
    : t('paywall.used', { used: n(props.used), max: n(props.max) })
})
const percent = computed(() => {
  if (props.max === null) return null
  if (props.used === null) return 100
  return Math.min(100, Math.round((props.used / Math.max(1, props.max)) * 100))
})
const full = computed(() => props.max !== null && props.used !== null && props.used >= props.max)
</script>

<template>
  <div class="flex flex-col gap-2 text-sm">
    <div class="flex items-baseline justify-between gap-3">
      <span class="min-w-0 font-medium wrap-anywhere">{{ label }}</span>
      <span class="shrink-0 font-semibold tabular-nums" :data-testid="numbersTestid">
        {{ numbers }}
      </span>
    </div>
    <div
      v-if="percent !== null"
      class="h-1.5 overflow-hidden rounded-full bg-border"
      aria-hidden="true"
    >
      <!-- Width via CSSOM (allowed by the strict CSP, unlike a style attribute in markup). -->
      <div
        class="h-full rounded-full"
        :class="full ? 'bg-danger' : 'bg-primary'"
        :style="{ width: `${percent}%` }"
      />
    </div>
    <slot />
  </div>
</template>
