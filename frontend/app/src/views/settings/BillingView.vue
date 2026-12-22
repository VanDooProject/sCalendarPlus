<script setup lang="ts">
import { computed, onScopeDispose, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQueryClient } from '@tanstack/vue-query'
import { useRoute, useRouter } from 'vue-router'
import { CircleCheck, ExternalLink, Info, TriangleAlert } from '@lucide/vue'
import { UiAlert, UiButton, UiSpinner } from '@scalenderplus/ui'
import ChooseActiveDialog from '@/components/ChooseActiveDialog.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import UsageMeter from '@/components/UsageMeter.vue'
import { billingQueryKey, useBilling, useBillingPortal, useCheckout } from '@/composables/billing'
import { useCalendars } from '@/composables/calendars'
import { entitlementsQueryKey, useEntitlements } from '@/composables/entitlements'
import { useGroups } from '@/composables/groups'
import { useEmailVerified, useSession } from '@/composables/session'
import { errorMessage } from '@/lib/errorMessages'
import { planKind } from '@/lib/planLimits'
import { formatPrice, proPrice } from '@/lib/prices'

/**
 * My plan, its subscription and how much of the limits is used. Paying and cancelling happen on the
 * provider's pages; the plan changes when the provider reports the payment, so after the checkout
 * this page asks until it has.
 */
const { t, n, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const queryClient = useQueryClient()
const { user } = useSession()
const verified = useEmailVerified()
const { query: entitlementsQuery, entitlements } = useEntitlements()
const { query: billingQuery, billing, active } = useBilling()
const checkout = useCheckout()
const portal = useBillingPortal()

// Usage changes with every calendar, group and permission: always current when the page opens.
void queryClient.invalidateQueries({ queryKey: entitlementsQueryKey })

// Instances without billing have no such page.
watch(
  () => entitlements.value?.plan,
  (plan) => {
    if (plan === 'selfhost') void router.replace({ name: 'settings-profile' })
  },
  { immediate: true },
)

const pollInterval = 2000
const pollAttempts = 15
type Returned = 'waiting' | 'done' | 'slow' | 'cancelled' | null
const returned = ref<Returned>(null)
let timer: ReturnType<typeof setTimeout> | undefined

async function poll(attempt: number) {
  await billingQuery.refetch()
  if (returned.value !== 'waiting') return
  if (active.value) {
    returned.value = 'done'
    await queryClient.invalidateQueries({ queryKey: entitlementsQueryKey })
  } else if (attempt >= pollAttempts) {
    returned.value = 'slow'
  } else {
    timer = setTimeout(() => void poll(attempt + 1), pollInterval)
  }
}

watch(
  () => route.query.checkout,
  (result) => {
    if (result === undefined) return
    if (result === 'cancelled') returned.value = 'cancelled'
    if (result === 'success') {
      returned.value = 'waiting'
      void poll(1)
    }
    // A reload or a bookmark must not show the message again.
    void router.replace({ name: 'settings-billing' })
  },
  { immediate: true },
)
onScopeDispose(() => {
  clearTimeout(timer)
  returned.value = null
})

function reload() {
  void queryClient.invalidateQueries({ queryKey: entitlementsQueryKey })
  void queryClient.invalidateQueries({ queryKey: billingQueryKey })
}

const loadError = computed(() => entitlementsQuery.error.value ?? billingQuery.error.value)

const date = (value: string) =>
  new Intl.DateTimeFormat(locale.value, { dateStyle: 'long' }).format(new Date(value))

const kind = computed(() => (entitlements.value ? planKind(entitlements.value) : 'unknown'))
const planTitle = computed(() => {
  switch (kind.value) {
    case 'unknown':
      return entitlements.value?.plan ?? ''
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
      return t('settings.billing.endsOn', { date: date(subscription.cancelAt) })
    }
    const interval = t(
      `settings.billing.paid.${subscription.interval === 'year' ? 'year' : 'month'}`,
    )
    return subscription.currentPeriodEnd
      ? t('settings.billing.renewsOn', { interval, date: date(subscription.currentPeriodEnd) })
      : interval
  }
  if (kind.value === 'trial') {
    return t('settings.billing.trialText', { date: date(entitlements.value!.trialEndsAt!) })
  }
  return kind.value === 'free' ? t('settings.billing.freeText') : ''
})

const offers = computed(() =>
  (['year', 'month'] as const).map((interval) => ({
    interval,
    price: t(`settings.billing.price.${interval}`, {
      price: formatPrice(proPrice[interval], locale.value),
    }),
  })),
)

const meters = computed(() => {
  const e = entitlements.value
  if (!e) return []
  return [
    { key: 'owned_calendars', used: e.usage.ownedCalendars, max: e.limits.ownedCalendars },
    { key: 'owned_groups', used: e.usage.ownedGroups, max: e.limits.ownedGroups },
    {
      key: 'events_with_overrides',
      used: e.usage.eventsWithOverrides,
      max: e.limits.eventsWithOverrides,
    },
  ] as const
})
const creators = computed(() => entitlements.value?.usage.eventsWithOverridesByCreator ?? [])
const groups = computed(() => entitlements.value?.usage.membersPerGroup ?? [])

/** What my plan governs, to choose from when it is over the limit. */
const calendarList = useCalendars()
const groupList = useGroups()
const billedGroupIds = computed(() => new Set(groups.value.map((group) => group.groupId)))
const billedItems = computed(() => ({
  owned_calendars: (calendarList.data.value ?? []).filter((calendar) =>
    calendar.owner.type === 'user'
      ? calendar.owner.id === user.value?.id
      : billedGroupIds.value.has(calendar.owner.id),
  ),
  owned_groups: (groupList.data.value ?? []).filter((group) => billedGroupIds.value.has(group.id)),
}))
const overLimit = (meter: (typeof meters.value)[number]) =>
  meter.key !== 'events_with_overrides' && meter.max !== null && meter.used > meter.max
const choosing = ref<'owned_calendars' | 'owned_groups'>('owned_calendars')
const chooseOpen = ref(false)
const chooseMax = computed(
  () => meters.value.find((meter) => meter.key === choosing.value)?.max ?? 0,
)

function choose(key: 'owned_calendars' | 'owned_groups') {
  choosing.value = key
  chooseOpen.value = true
}
</script>

<template>
  <div class="flex flex-col gap-6">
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
        {{ t('settings.billing.returned.done') }}
      </UiAlert>
      <UiAlert v-else-if="returned" role="status" data-testid="billing-returned">
        <template #icon><Info aria-hidden="true" /></template>
        {{ t(`settings.billing.returned.${returned}`) }}
      </UiAlert>
    </div>

    <UiAlert v-if="loadError" variant="danger" role="alert" data-testid="billing-error">
      <template #icon><TriangleAlert aria-hidden="true" /></template>
      {{ errorMessage(t, loadError) }}
      <UiButton variant="secondary" size="sm" class="mt-2" @click="reload">
        {{ t('common.retry') }}
      </UiButton>
    </UiAlert>
    <div v-else-if="!entitlements || !billing" class="flex justify-center py-10">
      <UiSpinner :label="t('common.loading')" />
    </div>

    <template v-if="entitlements && billing">
      <SettingsCard
        :title="t('settings.billing.planTitle')"
        :description="t('settings.billing.planDescription')"
      >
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
            <p v-if="planText" class="text-on-surface-muted" data-testid="billing-plan-text">
              {{ planText }}
            </p>
          </div>

          <div
            v-if="billing.checkoutAvailable"
            class="flex flex-col gap-3 rounded-xl border border-border bg-surface-muted p-4"
            data-testid="billing-upgrade"
          >
            <h3 class="font-semibold">{{ t('settings.billing.upgradeTitle') }}</h3>
            <p>{{ t('settings.billing.upgradeText') }}</p>
            <p v-if="kind === 'trial'" class="text-on-surface-muted">
              {{ t('settings.billing.upgradeInTrial') }}
            </p>
            <div class="flex flex-col gap-2 sm:flex-row">
              <UiButton
                v-for="offer in offers"
                :key="offer.interval"
                :variant="offer.interval === 'year' ? 'primary' : 'secondary'"
                :disabled="!verified || checkout.isPending.value"
                :loading="checkout.isPending.value && checkout.variables.value === offer.interval"
                :data-testid="`checkout-${offer.interval}`"
                @click="checkout.mutate(offer.interval)"
              >
                {{ offer.price }}
              </UiButton>
            </div>
            <p class="text-on-surface-muted">
              {{ verified ? t('settings.billing.priceNote') : t('settings.billing.verifyFirst') }}
            </p>
          </div>
          <p v-else-if="!active" class="text-on-surface-muted" data-testid="billing-unavailable">
            {{ t('paywall.comingSoon') }}
          </p>

          <div v-if="billing.portalAvailable" class="flex flex-col items-start gap-2">
            <UiButton
              variant="secondary"
              :loading="portal.isPending.value"
              data-testid="billing-portal"
              @click="portal.mutate()"
            >
              <ExternalLink class="size-4" aria-hidden="true" />
              {{ t('settings.billing.portal') }}
            </UiButton>
            <p class="text-on-surface-muted">{{ t('settings.billing.portalText') }}</p>
          </div>
        </div>
      </SettingsCard>

      <SettingsCard
        :title="t('settings.billing.usageTitle')"
        :description="t('settings.billing.usageDescription')"
      >
        <div class="flex flex-col gap-6" data-testid="billing-usage">
          <UsageMeter
            v-for="meter in meters"
            :key="meter.key"
            :label="t(`paywall.label.${meter.key}`)"
            :used="meter.used"
            :max="meter.max"
            :numbers-testid="`usage-${meter.key}`"
          >
            <ul
              v-if="meter.key === 'events_with_overrides' && creators.length > 0"
              :aria-label="t('settings.billing.byCreator')"
              class="flex flex-col gap-1 text-on-surface-muted"
              data-testid="usage-creators"
            >
              <li
                v-for="creator in creators"
                :key="creator.userId ?? 'none'"
                class="flex justify-between gap-3"
              >
                <span class="min-w-0 truncate">{{
                  creator.displayName ?? t('settings.billing.formerMember')
                }}</span>
                <span class="tabular-nums">{{ n(creator.count) }}</span>
              </li>
            </ul>
            <div
              v-else-if="overLimit(meter)"
              class="flex flex-col items-start gap-2"
              :data-testid="`over-${meter.key}`"
            >
              <p class="text-on-surface-muted">{{ t('settings.billing.overLimit') }}</p>
              <UiButton
                variant="secondary"
                size="sm"
                :data-testid="`choose-${meter.key}`"
                @click="choose(meter.key as 'owned_calendars' | 'owned_groups')"
              >
                {{ t('settings.billing.choose.open') }}
              </UiButton>
            </div>
          </UsageMeter>
          <UsageMeter
            v-for="group in groups"
            :key="group.groupId"
            :label="t('settings.billing.membersOf', { name: group.name })"
            :used="group.members"
            :max="entitlements.limits.membersPerGroup"
            numbers-testid="usage-members"
          />
        </div>
      </SettingsCard>
      <ChooseActiveDialog
        v-model:open="chooseOpen"
        :kind="choosing === 'owned_calendars' ? 'calendars' : 'groups'"
        :items="billedItems[choosing]"
        :max="chooseMax"
      />
    </template>
  </div>
</template>
