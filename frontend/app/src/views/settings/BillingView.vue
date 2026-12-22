<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQueryClient } from '@tanstack/vue-query'
import { useRouter } from 'vue-router'
import { TriangleAlert } from '@lucide/vue'
import { UiAlert, UiButton, UiSpinner } from '@scalendarplus/ui'
import ChooseActiveDialog from '@/components/ChooseActiveDialog.vue'
import BrandingAddOnCard from '@/components/BrandingAddOnCard.vue'
import CheckoutReturned from '@/components/CheckoutReturned.vue'
import PlanCard from '@/components/PlanCard.vue'
import PlanUsage from '@/components/PlanUsage.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import { billingQueryKey, useBilling, useBillingPortal, useCheckout } from '@/composables/billing'
import { brandKeys } from '@/composables/brands'
import { useCheckoutReturn } from '@/composables/checkoutReturn'
import { useCalendars } from '@/composables/calendars'
import { entitlementsQueryKey, useEntitlements } from '@/composables/entitlements'
import { useGroups } from '@/composables/groups'
import { useEmailVerified, useSession } from '@/composables/session'
import { errorMessage } from '@/lib/errorMessages'
import { formatPrice, proPrice, type BillingInterval } from '@/lib/prices'

/**
 * My plan, its subscription and how much of the limits is used. Paying and cancelling happen on the
 * provider's pages; the plan changes when the provider reports the payment.
 */
const { t, locale } = useI18n()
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

const { returned, bought } = useCheckoutReturn({
  paid: async (what) => {
    await billingQuery.refetch()
    return what === 'branding' ? billing.value?.branding.active === true : active.value !== null
  },
  onPaid: () =>
    Promise.all([
      queryClient.invalidateQueries({ queryKey: entitlementsQueryKey }),
      queryClient.invalidateQueries({ queryKey: brandKeys.all }),
    ]),
  page: () => ({ name: 'settings-billing' }),
})

function reload() {
  void queryClient.invalidateQueries({ queryKey: entitlementsQueryKey })
  void queryClient.invalidateQueries({ queryKey: billingQueryKey })
}

const loadError = computed(() => entitlementsQuery.error.value ?? billingQuery.error.value)

const offer = computed(() => {
  const price = (interval: BillingInterval) =>
    t(`settings.billing.price.${interval}`, {
      price: formatPrice(proPrice[interval], locale.value),
    })
  return {
    title: t('paywall.planNames.pro'),
    text: t('settings.billing.upgradeText'),
    note: t('settings.billing.priceNote'),
    prices: { month: price('month'), year: price('year') },
  }
})

/** What my plan governs, to choose from when it is over the limit. */
const calendarList = useCalendars()
const groupList = useGroups()
const billedGroupIds = computed(
  () => new Set(entitlements.value?.usage.membersPerGroup.map((group) => group.groupId)),
)
const billedItems = computed(() => ({
  owned_calendars: (calendarList.data.value ?? []).filter((calendar) =>
    calendar.owner.type === 'user'
      ? calendar.owner.id === user.value?.id
      : billedGroupIds.value.has(calendar.owner.id),
  ),
  owned_groups: (groupList.data.value ?? []).filter((group) => billedGroupIds.value.has(group.id)),
}))
const choosing = ref<'owned_calendars' | 'owned_groups'>('owned_calendars')
const chooseOpen = ref(false)
const chooseMax = computed(() => {
  const limits = entitlements.value?.limits
  return (choosing.value === 'owned_calendars' ? limits?.ownedCalendars : limits?.ownedGroups) ?? 0
})

function choose(key: 'owned_calendars' | 'owned_groups') {
  choosing.value = key
  chooseOpen.value = true
}
</script>

<template>
  <div class="flex flex-col gap-6">
    <CheckoutReturned
      :returned="returned"
      :plan="t(bought === 'branding' ? 'branding.addOn.title' : 'paywall.planNames.pro')"
    />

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
      <PlanCard
        :title="t('settings.billing.planTitle')"
        :description="t('settings.billing.planDescription')"
        :entitlements="entitlements"
        :billing="billing"
        :offer="offer"
        :verified="verified"
        :pending="checkout.isPending.value ? (checkout.variables.value ?? null) : null"
        :portal-pending="portal.isPending.value"
        @checkout="checkout.mutate($event)"
        @portal="portal.mutate()"
      >
        <template #free>{{ t('settings.billing.freeText') }}</template>
      </PlanCard>
      <BrandingAddOnCard :add-on="billing.branding" :organization-id="null" :verified="verified" />

      <SettingsCard
        :title="t('settings.billing.usageTitle')"
        :description="t('settings.billing.usageDescription')"
      >
        <PlanUsage :entitlements="entitlements" :groups-label="t('paywall.label.owned_groups')">
          <template #over="{ kind }">
            <UiButton
              variant="secondary"
              size="sm"
              :data-testid="`choose-${kind}`"
              @click="choose(kind)"
            >
              {{ t('settings.billing.choose.open') }}
            </UiButton>
          </template>
        </PlanUsage>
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
