<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { TriangleAlert } from '@lucide/vue'
import { UiAlert, UiButton } from '@scalenderplus/ui'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import type { Billing } from '@/composables/billing'
import { useBrandingCheckout, useBrands } from '@/composables/brands'
import { useBrand } from '@/config'
import { errorMessage } from '@/lib/errorMessages'
import { brandingPrice, formatPrice } from '@/lib/prices'

/** The add-on for own branding of a user (`null`) or an organization: its state and buying it. */
const props = defineProps<{
  addOn: Billing['branding']
  organizationId: string | null
  verified: boolean
}>()
const { t, locale } = useI18n()
const product = useBrand()
const checkout = useBrandingCheckout(() => props.organizationId)
const brands = useBrands(() => props.organizationId)

const plan = computed(() =>
  t(`paywall.planNames.${props.organizationId === null ? 'pro' : 'team'}`),
)
const date = (value: string) =>
  new Intl.DateTimeFormat(locale.value, { dateStyle: 'long' }).format(new Date(value))
const state = computed(() => {
  const { cancelAt, currentPeriodEnd, granted, grantEndsAt } = props.addOn
  if (granted) {
    return grantEndsAt
      ? t('branding.addOn.grantedUntil', { date: date(grantEndsAt) })
      : t('branding.addOn.granted')
  }
  if (cancelAt) return t('branding.addOn.endsOn', { date: date(cancelAt) })
  return currentPeriodEnd
    ? t('branding.addOn.renewsOn', { date: date(currentPeriodEnd) })
    : t('branding.addOn.active')
})
const price = computed(() =>
  t('branding.addOn.price', {
    price: formatPrice(brandingPrice[props.organizationId === null ? 'pro' : 'team'], locale.value),
  }),
)
const size = computed(() => {
  const { maxBrands, maxPagesPerBrand } = brands.data.value ?? {}
  return maxBrands == null || maxPagesPerBrand == null
    ? null
    : t('branding.addOn.size', { brands: maxBrands, pages: maxPagesPerBrand }, maxBrands)
})
</script>

<template>
  <SettingsCard :title="t('branding.addOn.title')" :description="t('branding.addOn.description')">
    <div class="flex flex-col gap-4 text-sm" data-testid="branding-addon">
      <UiAlert v-if="addOn.status === 'past_due'" variant="warning">
        <template #icon><TriangleAlert aria-hidden="true" /></template>
        {{ t('settings.billing.pastDue') }}
      </UiAlert>
      <p v-if="addOn.active" class="font-medium" data-testid="branding-addon-state">{{ state }}</p>
      <p v-if="size" data-testid="branding-addon-size">{{ size }}</p>
      <template v-if="!addOn.active && addOn.forSale">
        <template v-if="addOn.checkoutAvailable">
          <FormAlert
            :message="checkout.error.value ? errorMessage(t, checkout.error.value) : null"
          />
          <UiButton
            class="self-start"
            :disabled="!verified"
            :loading="checkout.isPending.value"
            data-testid="branding-checkout"
            @click="checkout.mutate()"
          >
            {{ price }}
          </UiButton>
          <p class="text-on-surface-muted">
            {{ verified ? t('settings.billing.priceNote') : t('settings.billing.verifyFirst') }}
          </p>
        </template>
        <p v-else class="text-on-surface-muted" data-testid="branding-needs-plan">
          {{ price }}. {{ t('branding.addOn.needsPlan', { plan }) }}
        </p>
      </template>
      <p v-if="!addOn.granted" class="text-on-surface-muted">
        {{ t('branding.addOn.reseller') }}
        <a
          v-if="product.supportEmail"
          :href="`mailto:${product.supportEmail}`"
          class="font-medium text-primary underline underline-offset-2"
          data-testid="branding-contact"
          >{{ product.supportEmail }}</a
        >
      </p>
      <RouterLink
        v-if="organizationId === null"
        :to="{ name: 'settings-branding' }"
        class="self-start font-medium text-primary underline underline-offset-2"
        data-testid="branding-manage"
        >{{ t('branding.manage') }}</RouterLink
      >
    </div>
  </SettingsCard>
</template>
