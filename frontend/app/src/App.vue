<script setup lang="ts">
import { nextTick, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { UiToaster } from '@scalendarplus/ui'
import PaywallDialog from '@/components/PaywallDialog.vue'
import UpdatePrompt from '@/components/UpdatePrompt.vue'
import QuickHideScreen from '@/components/QuickHideScreen.vue'
import { useQuickHide } from '@/composables/quickHide'
import { useGuestLook } from '@/composables/guestLook'
import { useBrand } from '@/config'

const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const brand = useBrand()
const { hidden } = useQuickHide({ listen: true })
const guestLook = useGuestLook()

// Page title per route and language.
watch(
  [() => route.meta.title, locale, hidden, guestLook],
  ([title]) => {
    if (hidden.value) {
      document.title = t('quickHide.title')
      return
    }
    // A customer's page has their name, and none while it is not known yet.
    const name = guestLook.value === undefined ? '' : (guestLook.value?.brand?.name ?? brand.name)
    document.title = [title && t(title), name].filter(Boolean).join(' · ')
  },
  { immediate: true },
)

// After client-side navigation, move focus to the new page's heading so screen readers announce it
// (the initial load keeps the browser's default focus).
router.afterEach(async (to, from, failure) => {
  if (failure || from.matched.length === 0 || to.path === from.path) return
  await nextTick()
  const heading = document.querySelector<HTMLElement>('main h1')
  if (heading) {
    heading.tabIndex = -1
    heading.focus({ preventScroll: true })
  }
})
</script>

<template>
  <QuickHideScreen v-if="hidden" />
  <template v-else>
    <RouterView />
    <!-- It asks who is signed in, which embedded pages never do. -->
    <PaywallDialog v-if="route.matched.length > 0 && !route.meta.embed" />
    <UpdatePrompt />
    <UiToaster :label="t('a11y.notifications')" :close-label="t('common.close')" />
  </template>
</template>
