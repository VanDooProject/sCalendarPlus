<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQueryClient } from '@tanstack/vue-query'
import { useRoute, useRouter } from 'vue-router'
import { ArrowLeft, SearchX, Trash2 } from '@lucide/vue'
import { UiButton, UiField, UiInput, UiSpinner, useToast } from '@scalendarplus/ui'
import { api } from '@/api'
import BrandingAddOnCard from '@/components/BrandingAddOnCard.vue'
import CheckoutReturned from '@/components/CheckoutReturned.vue'
import ConfirmDialog from '@/components/ConfirmDialog.vue'
import EmptyState from '@/components/EmptyState.vue'
import FormAlert from '@/components/FormAlert.vue'
import PlanCard from '@/components/PlanCard.vue'
import PlanUsage from '@/components/PlanUsage.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import BrandsCard from '@/components/branding/BrandsCard.vue'
import OrganizationGroups from '@/components/organizations/OrganizationGroups.vue'
import OrganizationMembers from '@/components/organizations/OrganizationMembers.vue'
import OrganizationRoleBadge from '@/components/organizations/OrganizationRoleBadge.vue'
import { brandKeys } from '@/composables/brands'
import { useCheckoutReturn } from '@/composables/checkoutReturn'
import { useForm, useValidators } from '@/composables/form'
import {
  organizationKeys,
  refreshOrganizations,
  useOrganization,
  useOrganizationBilling,
  useOrganizationChange,
  useOrganizationCheckout,
  useOrganizationPortal,
  useOrganizationUsage,
} from '@/composables/organizations'
import { useEmailVerified } from '@/composables/session'
import { call } from '@/lib/apiError'
import { errorMessage, isApiError } from '@/lib/errorMessages'
import {
  asOrganizationRole,
  canManageOrganization,
  organizationErrorMessage,
} from '@/lib/organizations'
import {
  formatPrice,
  readersPerSeat,
  teamMinSeats,
  teamSeatPrice,
  type BillingInterval,
} from '@/lib/prices'

/**
 * An organization: its Team subscription (owners), usage and groups (admins and owners) and members
 * (docs/product/plans.md "Organizations").
 */
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const toast = useToast()
const queryClient = useQueryClient()
const rules = useValidators()
const verified = useEmailVerified()

const id = computed(() => String(route.params.organizationId ?? ''))
const query = useOrganization(id)
const organization = computed(() => query.data.value?.organization ?? null)
const etag = computed(() => query.data.value?.etag ?? '*')
const notFound = computed(() => isApiError(query.error.value, 'not_found'))
const myRole = computed(() => asOrganizationRole(organization.value?.myRole))
const owner = computed(() => organization.value !== null && myRole.value === 'owner')
const manager = computed(() => organization.value !== null && canManageOrganization(myRole.value))
const run = useOrganizationChange()

const usage = useOrganizationUsage(id, manager)
const {
  query: billingQuery,
  billing,
  active,
} = useOrganizationBilling(id, () => owner.value && organization.value?.plan !== 'selfhost')
const checkout = useOrganizationCheckout(id)
const portal = useOrganizationPortal(id)
const planError = computed(() => usage.error.value ?? billingQuery.error.value)

const { returned, bought } = useCheckoutReturn({
  paid: async (what) => {
    await billingQuery.refetch()
    return what === 'branding' ? billing.value?.branding.active === true : active.value !== null
  },
  onPaid: () =>
    Promise.all([
      refreshOrganizations(queryClient),
      queryClient.invalidateQueries({ queryKey: brandKeys.all }),
    ]),
  page: () => ({ name: 'organization', params: { organizationId: id.value } }),
})

const offer = computed(() => {
  const price = (interval: BillingInterval) =>
    t(`organizations.plan.price.${interval}`, {
      price: formatPrice(teamSeatPrice[interval], locale.value),
    })
  return {
    title: t('paywall.planNames.team'),
    text: t('organizations.plan.upgradeText'),
    note: t('organizations.plan.priceNote', { count: teamMinSeats }),
    prices: { month: price('month'), year: price('year') },
  }
})

// Renaming.
const formRef = ref<HTMLFormElement>()
const form = useForm({ name: '' }, { formRef, validate: (v) => ({ name: rules.required(v.name) }) })
const dirty = computed(() => form.values.name.trim() !== (organization.value?.name ?? ''))
watch(
  () => organization.value?.name,
  (name) => form.reset({ name: name ?? '' }),
  { immediate: true },
)
async function rename() {
  await form.submit(async (v) => {
    await run(() =>
      call(
        api.PATCH('/api/v1/orgs/{id}', {
          params: { path: { id: id.value }, header: { 'If-Match': etag.value } },
          body: { name: v.name.trim() },
        }),
      ),
    )
    toast.success(t('organizations.settings.saved'))
  })
}

const deleteOpen = ref(false)
async function remove() {
  const deleted = id.value
  const name = organization.value?.name ?? ''
  try {
    await call(
      api.DELETE('/api/v1/orgs/{id}', {
        params: { path: { id: deleted }, header: { 'If-Match': etag.value } },
      }),
    )
  } catch (error) {
    if (isApiError(error, 'precondition_failed')) await query.refetch()
    throw error
  }
  await router.push({ name: 'settings-organizations' })
  queryClient.removeQueries({ queryKey: organizationKeys.detail(deleted) })
  await refreshOrganizations(queryClient)
  toast.success(t('organizations.settings.deleted', { name }))
}
</script>

<template>
  <div class="mx-auto flex max-w-3xl flex-col gap-6">
    <RouterLink
      :to="{ name: 'settings-organizations' }"
      class="inline-flex w-fit items-center gap-1.5 rounded-md text-sm font-medium text-on-surface-muted hover:text-on-surface focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-focus"
      data-testid="organization-back"
    >
      <ArrowLeft class="size-4" aria-hidden="true" />{{ t('organizations.back') }}
    </RouterLink>

    <div v-if="query.isPending.value" class="flex justify-center py-10">
      <UiSpinner :label="t('common.loading')" />
    </div>
    <template v-else-if="notFound">
      <h1 class="sr-only">{{ t('organizations.notFoundTitle') }}</h1>
      <EmptyState
        :title="t('organizations.notFoundTitle')"
        :description="t('organizations.notFoundText')"
        data-testid="organization-not-found"
      >
        <template #icon><SearchX aria-hidden="true" /></template>
      </EmptyState>
    </template>
    <div
      v-else-if="!organization"
      class="flex flex-col items-start gap-3 rounded-2xl border border-border bg-surface-raised p-5 text-sm"
      role="alert"
    >
      <h1 class="sr-only">{{ t('organizations.title') }}</h1>
      <p>{{ errorMessage(t, query.error.value) }}</p>
      <UiButton variant="secondary" size="sm" @click="query.refetch()">
        {{ t('common.retry') }}
      </UiButton>
    </div>

    <template v-else>
      <header class="flex flex-col gap-2">
        <div class="flex flex-wrap items-center gap-x-3 gap-y-2">
          <h1
            class="text-2xl font-semibold tracking-tight break-words"
            data-testid="organization-title"
          >
            {{ organization.name }}
          </h1>
          <span class="sr-only">{{ t('groups.yourRole') }}:</span>
          <OrganizationRoleBadge :role="organization.myRole" />
        </div>
        <p class="text-sm text-on-surface-muted">
          {{ t('organizations.memberCount', organization.memberCount) }}
        </p>
      </header>

      <CheckoutReturned
        :returned="returned"
        :plan="t(bought === 'branding' ? 'branding.addOn.title' : 'paywall.planNames.team')"
      />

      <template v-if="manager">
        <SettingsCard
          v-if="planError"
          :title="t('organizations.plan.title')"
          :description="t('organizations.plan.description')"
        >
          <div class="flex flex-col items-start gap-3 text-sm" role="alert">
            <p>{{ errorMessage(t, planError) }}</p>
            <UiButton
              variant="secondary"
              size="sm"
              @click="queryClient.invalidateQueries({ queryKey: organizationKeys.detail(id) })"
            >
              {{ t('common.retry') }}
            </UiButton>
          </div>
        </SettingsCard>
        <template v-else-if="usage.data.value">
          <PlanCard
            v-if="billing"
            :title="t('organizations.plan.title')"
            :description="t('organizations.plan.description')"
            :entitlements="usage.data.value"
            :billing="billing"
            :offer="offer"
            :verified="verified"
            :pending="checkout.isPending.value ? (checkout.variables.value ?? null) : null"
            :portal-pending="portal.isPending.value"
            @checkout="checkout.mutate($event)"
            @portal="portal.mutate()"
          >
            <template #free>{{ t('organizations.plan.freeText') }}</template>
            <template v-if="active" #details>
              <p class="text-on-surface-muted" data-testid="organization-seats">
                {{ t('organizations.plan.seats', active.seats) }}
              </p>
              <p
                v-if="active.status !== 'past_due' && usage.data.value.usage.seats !== active.seats"
                class="text-on-surface-muted"
                data-testid="organization-seats-next"
              >
                {{ t('organizations.plan.seatsNext', usage.data.value.usage.seats) }}
              </p>
              <p class="text-on-surface-muted">
                {{ t('organizations.plan.seatsHint', { readers: readersPerSeat }) }}
              </p>
            </template>
          </PlanCard>
          <BrandingAddOnCard
            v-if="billing"
            :add-on="billing.branding"
            :organization-id="organization.id"
            :verified="verified"
          />
          <SettingsCard
            :title="t('settings.billing.usageTitle')"
            :description="t('organizations.plan.usageDescription')"
          >
            <PlanUsage
              :entitlements="usage.data.value"
              :groups-label="t('organizations.groups.title')"
            />
          </SettingsCard>
        </template>
        <OrganizationGroups :organization="organization" />
        <BrandsCard :organization-id="organization.id" />
      </template>

      <OrganizationMembers :organization="organization" />

      <template v-if="owner">
        <form ref="formRef" novalidate data-testid="organization-form" @submit.prevent="rename">
          <SettingsCard
            :title="t('organizations.settings.title')"
            :description="t('organizations.settings.description')"
          >
            <div class="flex flex-col gap-5">
              <FormAlert :message="form.formError.value" />
              <UiField :label="t('organizations.name')" :errors="form.errors('name')" required>
                <UiInput
                  v-model="form.values.name"
                  name="name"
                  maxlength="100"
                  autocomplete="off"
                  data-testid="organization-rename"
                />
              </UiField>
            </div>
            <template #footer>
              <UiButton
                type="submit"
                :disabled="!dirty"
                :loading="form.pending.value"
                data-testid="organization-save"
              >
                {{ t('common.save') }}
              </UiButton>
            </template>
          </SettingsCard>
        </form>

        <SettingsCard
          :title="t('organizations.settings.deleteTitle')"
          :description="t('organizations.settings.deleteText')"
        >
          <UiButton variant="danger" data-testid="organization-delete" @click="deleteOpen = true">
            <Trash2 class="size-4" aria-hidden="true" />{{ t('organizations.settings.delete') }}
          </UiButton>
        </SettingsCard>
        <ConfirmDialog
          v-model:open="deleteOpen"
          :title="t('organizations.settings.deleteAsk', { name: organization.name })"
          :description="t('organizations.settings.deleteAskText')"
          :submit-label="t('organizations.settings.delete')"
          :action="remove"
          :error-message="(e) => organizationErrorMessage(t, e, 'delete')"
        />
      </template>
    </template>
  </div>
</template>
