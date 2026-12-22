<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { UiButton } from '@scalenderplus/ui'
import { useQuickHide } from '@/composables/quickHide'

/** The neutral screen of quick-hide: a clock without the product's name, logo or any account data. */
const { t, locale } = useI18n()
const { resume } = useQuickHide()

const now = ref(new Date())
let timer: ReturnType<typeof setInterval> | undefined
onMounted(() => (timer = setInterval(() => (now.value = new Date()), 1000)))
onBeforeUnmount(() => clearInterval(timer))

const time = computed(() =>
  new Intl.DateTimeFormat(locale.value, { timeStyle: 'short' }).format(now.value),
)
const date = computed(() =>
  new Intl.DateTimeFormat(locale.value, { dateStyle: 'full' }).format(now.value),
)

const pending = ref(false)
const failed = ref(false)
async function proceed() {
  pending.value = true
  failed.value = false
  try {
    await resume()
  } catch {
    failed.value = true
  } finally {
    pending.value = false
  }
}
</script>

<template>
  <main
    class="flex min-h-dvh flex-col items-center justify-center gap-3 bg-surface px-4 text-on-surface"
    data-testid="quick-hide-screen"
  >
    <h1 class="text-6xl font-light tabular-nums">{{ time }}</h1>
    <p class="text-on-surface-muted">{{ date }}</p>
    <UiButton
      variant="ghost"
      class="mt-10"
      :loading="pending"
      data-testid="quick-hide-continue"
      @click="proceed"
    >
      {{ t('quickHide.continue') }}
    </UiButton>
    <p v-if="failed" role="alert" class="text-sm text-on-surface-muted">
      {{ t('quickHide.offline') }}
    </p>
  </main>
</template>
