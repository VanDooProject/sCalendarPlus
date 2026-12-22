<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { ExternalLink, TriangleAlert } from '@lucide/vue'
import { UiAlert, UiButton } from '@scalenderplus/ui'
import SettingsCard from '@/components/SettingsCard.vue'
import { activeSubscription, type Billing } from '@/composables/billing'
import type { Entitlements } from '@/composables/entitlements'
import { planKind } from '@/lib/planLimits'
import type { BillingInterval } from '@/lib/prices'

/** A plan with its subscription, the offer to subscribe and the way to the provider's portal. */
const props = defineProps<{
  title: string
  description: string
  entitlements: Entitlements
  billing: Billing
  /** What is for sale here. */
  offer: {
    title: string
    text: string
    note: string
    prices: Record<BillingInterval, string>
  }
  /** Subscribing needs a confirmed email address. */
  verified: boolean
  /** The checkout being opened. */
  pending: BillingInterval | null
  portalPending: boolean
}>()
const emit = defineEmits<{ checkout: [interval: BillingInterval]; portal: [] }>()

const { t, locale } = useI18n()

const intervals = ['year', 'month'] as const
const date = (value: string) =>
  new Intl.DateTimeFormat(locale.value, { dateStyle: 'long' }).format(new Date(value))

const active = computed(() => activeSubscription(props.billing))
const kind = computed(() => planKind(props.entitlements))
const planTitle = computed(() => {
  switch (kind.value) {
    case 'unknown':
      return props.entitlements.plan
    case 'trial':
      return t('settings.billing.trialTitle')
    default:
      return t(`paywall.planNames.${kind.value}`)
  }
})
const planText = computed(() => {
  const subscription = active.value
  if (subscription) {
    if (subscription.cancelAt) {
      return t('settings.billing.endsOn', {
        plan: planTitle.value,
        date: date(subscription.cancelAt),
      })
    }
    const interval = t(
      `settings.billing.paid.${subscription.interval === 'year' ? 'year' : 'month'}`,
    )
    return subscription.currentPeriodEnd
      ? t('settings.billing.renewsOn', { interval, date: date(subscription.currentPeriodEnd) })
      : interval
  }
  const grant = props.billing.grant
  if (grant) {
    return grant.endsAt
      ? t('settings.billing.grantedUntil', { date: date(grant.endsAt) })
      : t('settings.billing.granted')
  }
  if (kind.value === 'trial') {
    return t('settings.billing.trialText', { date: date(props.entitlements.trialEndsAt!) })
  }
  return ''
})
</script>

<template>
  <SettingsCard :title="title" :description="description">
    <div class="flex flex-col gap-4 text-sm">
      <UiAlert
        v-if="active?.status === 'past_due'"
        variant="warning"
        data-testid="billing-past-due"
      >
        <template #icon><TriangleAlert aria-hidden="true" /></template>
        {{ t('settings.billing.pastDue') }}
      </UiAlert>
      <div class="flex flex-col gap-1">
        <p class="text-lg font-semibold" data-testid="billing-plan">{{ planTitle }}</p>
        <p
          v-if="planText || $slots.free"
          class="text-on-surface-muted"
          data-testid="billing-plan-text"
        >
          {{ planText }}<slot v-if="kind === 'free' && !planText" name="free" />
        </p>
        <slot name="details" />
      </div>

      <div
        v-if="billing.checkoutAvailable"
        class="flex flex-col gap-3 rounded-xl border border-border bg-surface-muted p-4"
        data-testid="billing-upgrade"
      >
        <h3 class="font-semibold">{{ offer.title }}</h3>
        <p>{{ offer.text }}</p>
        <p v-if="kind === 'trial'" class="text-on-surface-muted">
          {{ t('settings.billing.upgradeInTrial') }}
        </p>
        <div class="flex flex-col gap-2 sm:flex-row">
          <UiButton
            v-for="interval in intervals"
            :key="interval"
            :variant="interval === 'year' ? 'primary' : 'secondary'"
            :disabled="!verified || pending !== null"
            :loading="pending === interval"
            :data-testid="`checkout-${interval}`"
            @click="emit('checkout', interval)"
          >
            {{ offer.prices[interval] }}
          </UiButton>
        </div>
        <p class="text-on-surface-muted">
          {{ verified ? offer.note : t('settings.billing.verifyFirst') }}
        </p>
      </div>
      <p
        v-else-if="!active && !billing.grant"
        class="text-on-surface-muted"
        data-testid="billing-unavailable"
      >
        {{ t('paywall.comingSoon') }}
      </p>

      <div v-if="billing.portalAvailable" class="flex flex-col items-start gap-2">
        <UiButton
          variant="secondary"
          :loading="portalPending"
          data-testid="billing-portal"
          @click="emit('portal')"
        >
          <ExternalLink class="size-4" aria-hidden="true" />
          {{ t('settings.billing.portal') }}
        </UiButton>
        <p class="text-on-surface-muted">{{ t('settings.billing.portalText') }}</p>
      </div>
    </div>
  </SettingsCard>
</template>
