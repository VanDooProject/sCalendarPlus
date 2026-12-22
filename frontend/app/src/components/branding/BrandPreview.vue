<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { paletteOf } from '@/lib/brandColor'
import { useBrand } from '@/config'

/** What a brand looks like: logo, name and a button, on the page's background. */
const props = defineProps<{
  name: string
  logoUrl: string | null
  color: string
  theme: string
}>()
const { t } = useI18n()
const product = useBrand()

const dark = computed(() => props.theme === 'dark')
const colors = computed(() => {
  // The steps of tokens.css; computed here because the palette belongs to the whole document.
  const { hue, chroma } = paletteOf(props.color) ?? { hue: product.hue, chroma: 1 }
  const shade = Math.max(0, 0.08 * Math.cos(((hue - 180) * Math.PI) / 180) - 0.006)
  const color = (l: number, c: number) => `oklch(${l.toFixed(3)} ${(c * chroma).toFixed(3)} ${hue})`
  return dark.value
    ? {
        page: color(0.225, 0.016),
        text: color(0.95, 0.008),
        button: color(0.78, 0.12),
        on: color(0.2, 0.05),
      }
    : { page: '#ffffff', text: color(0.22, 0.02), button: color(0.52 - shade, 0.21), on: '#ffffff' }
})
</script>

<template>
  <div class="flex flex-col gap-1.5">
    <p class="text-sm font-medium">{{ t('branding.form.preview') }}</p>
    <div
      class="flex flex-wrap items-center justify-between gap-4 rounded-xl border border-border p-4"
      :style="{ backgroundColor: colors.page, color: colors.text }"
      data-testid="brand-preview"
    >
      <span class="flex min-w-0 items-center gap-2.5">
        <img v-if="logoUrl" :src="logoUrl" alt="" class="h-8 w-auto max-w-32 object-contain" />
        <span class="truncate font-semibold">{{ name || t('branding.form.name') }}</span>
      </span>
      <span
        class="rounded-lg px-4 py-2 text-sm font-medium"
        :style="{ backgroundColor: colors.button, color: colors.on }"
        aria-hidden="true"
        >{{ t('booking.submit') }}</span
      >
    </div>
  </div>
</template>
