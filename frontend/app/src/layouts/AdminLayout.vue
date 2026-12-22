<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { SearchX, ShieldAlert } from '@lucide/vue'
import { UiAlert, UiButton, UiSpinner } from '@scalendarplus/ui'
import EmptyState from '@/components/EmptyState.vue'
import FormAlert from '@/components/FormAlert.vue'
import PageHeader from '@/components/PageHeader.vue'
import TextLink from '@/components/TextLink.vue'
import { useAdminOverview } from '@/composables/admin'
import { errorMessage, isApiError } from '@/lib/errorMessages'

/** `/admin`: the admin console. The api decides who gets in; everybody else sees "not found". */
const { t, n } = useI18n()
const overview = useAdminOverview()
const error = computed(() => overview.error.value)

const tabs = [
  { to: { name: 'admin-users' }, label: 'admin.users.title', testid: 'tab-admin-users' },
  {
    to: { name: 'admin-organizations' },
    label: 'admin.organizations.title',
    testid: 'tab-admin-organizations',
  },
  { to: { name: 'admin-reports' }, label: 'admin.reports.title', testid: 'tab-admin-reports' },
  { to: { name: 'admin-features' }, label: 'admin.features.title', testid: 'tab-admin-features' },
] as const
const numbers = ['users', 'newUsers', 'suspendedUsers', 'openAbuseReports'] as const
</script>

<template>
  <div class="mx-auto flex max-w-4xl flex-col gap-6">
    <div v-if="overview.isPending.value" class="flex justify-center py-24">
      <UiSpinner class="size-8 text-primary" :label="t('common.loading')" />
    </div>
    <EmptyState
      v-else-if="isApiError(error, 'not_found')"
      :title="t('notFound.title')"
      data-testid="admin-not-found"
    >
      <template #icon><SearchX aria-hidden="true" /></template>
    </EmptyState>
    <template v-else>
      <PageHeader :title="t('admin.title')" :description="t('admin.description')" />
      <UiAlert
        v-if="isApiError(error, 'two_factor_required')"
        variant="warning"
        data-testid="admin-two-factor"
      >
        <template #icon><ShieldAlert aria-hidden="true" /></template>
        {{ t('admin.twoFactor') }}
        <TextLink :to="{ name: 'settings-security' }">{{ t('admin.twoFactorAction') }}</TextLink>
      </UiAlert>
      <div v-else-if="!overview.data.value" class="flex flex-col items-start gap-2">
        <FormAlert :message="errorMessage(t, error)" />
        <UiButton variant="secondary" size="sm" @click="overview.refetch()">
          {{ t('common.retry') }}
        </UiButton>
      </div>
      <template v-else>
        <dl class="grid grid-cols-2 gap-3 sm:grid-cols-4" data-testid="admin-overview">
          <div
            v-for="key in numbers"
            :key="key"
            class="flex flex-col-reverse justify-end rounded-xl border border-border bg-surface-raised px-4 py-3"
          >
            <dt class="text-sm text-on-surface-muted">{{ t(`admin.overview.${key}`) }}</dt>
            <dd class="text-2xl font-semibold" :data-testid="`admin-count-${key}`">
              {{ n(overview.data.value[key]) }}
            </dd>
          </div>
        </dl>
        <nav :aria-label="t('admin.title')" class="border-b border-border">
          <ul class="-mb-px flex flex-wrap gap-x-6">
            <li v-for="tab in tabs" :key="tab.testid">
              <RouterLink
                :to="tab.to"
                :data-testid="tab.testid"
                class="inline-flex h-11 items-center border-b-2 border-transparent text-sm font-medium text-on-surface-muted transition-colors hover:border-border-strong hover:text-on-surface focus-visible:outline-2 focus-visible:outline-focus"
                exact-active-class="!border-primary !text-on-surface"
              >
                {{ t(tab.label) }}
              </RouterLink>
            </li>
          </ul>
        </nav>
        <RouterView />
      </template>
    </template>
  </div>
</template>
