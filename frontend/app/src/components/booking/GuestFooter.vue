<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useGuestLook } from '@/composables/guestLook'
import { useBrand } from '@/config'

/** Below guest pages: the customer's imprint, on plan Free who makes this, and how to report the page. */
const { t } = useI18n()
const look = useGuestLook()
const product = useBrand()
const origin = location.origin
/** The report form in a new tab, filled in with the address of the booking page. */
const reportUrl = computed(
  () =>
    look.value &&
    `${origin}/report-abuse#url=${encodeURIComponent(`${origin}/book/${look.value.slug}`)}`,
)
const link =
  'rounded-sm underline underline-offset-2 hover:text-on-surface focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-focus'
</script>

<template>
  <footer
    v-if="look && reportUrl"
    class="flex flex-wrap items-center justify-center gap-x-4 gap-y-1 text-center text-xs text-on-surface-muted"
  >
    <a
      v-if="look.brand?.imprintUrl"
      :href="look.brand.imprintUrl"
      target="_blank"
      rel="noopener noreferrer nofollow"
      :class="link"
      data-testid="guest-imprint"
      >{{ t('legal.imprint') }}</a
    >
    <a
      v-if="look.poweredBy"
      :href="origin"
      target="_blank"
      rel="noopener"
      :class="link"
      data-testid="powered-by"
      >{{ t('booking.poweredBy', { name: product.name }) }}</a
    >
    <a
      :href="reportUrl"
      target="_blank"
      rel="noopener noreferrer nofollow"
      :class="link"
      data-testid="guest-report"
      >{{ t('booking.report') }}</a
    >
  </footer>
</template>
