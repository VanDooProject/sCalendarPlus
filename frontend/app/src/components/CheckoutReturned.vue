<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { CircleCheck, Info } from '@lucide/vue'
import { UiAlert, UiSpinner } from '@scalendarplus/ui'
import type { CheckoutReturned } from '@/composables/checkoutReturn'

/** What came of a checkout the user is back from (composables/checkoutReturn.ts). */
defineProps<{ returned: CheckoutReturned; plan: string }>()

const { t } = useI18n()
</script>

<template>
  <div aria-live="polite" class="empty:-mb-6">
    <UiAlert v-if="returned === 'waiting'" role="status" data-testid="billing-returned">
      <template #icon><UiSpinner /></template>
      {{ t('settings.billing.returned.waiting') }}
    </UiAlert>
    <UiAlert
      v-else-if="returned === 'done'"
      variant="success"
      role="status"
      data-testid="billing-returned"
    >
      <template #icon><CircleCheck aria-hidden="true" /></template>
      {{ t('settings.billing.returned.done', { plan }) }}
    </UiAlert>
    <UiAlert v-else-if="returned" role="status" data-testid="billing-returned">
      <template #icon><Info aria-hidden="true" /></template>
      {{ t(`settings.billing.returned.${returned}`, { plan }) }}
    </UiAlert>
  </div>
</template>
