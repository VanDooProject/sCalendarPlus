<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import PageHeader from '@/components/PageHeader.vue'
import { useEntitlements } from '@/composables/entitlements'
import { useOrganizations } from '@/composables/organizations'

const { t } = useI18n()
const { entitlements } = useEntitlements()
const organizations = useOrganizations()

const allTabs = [
  { to: { name: 'settings-profile' }, label: 'settings.profile.title', testid: 'tab-profile' },
  { to: { name: 'settings-security' }, label: 'settings.security.title', testid: 'tab-security' },
  { to: { name: 'settings-api-tokens' }, label: 'apiTokens.title', testid: 'tab-api-tokens' },
  { to: { name: 'settings-feeds' }, label: 'feeds.title', testid: 'tab-feeds' },
  {
    to: { name: 'settings-notifications' },
    label: 'settings.notifications.title',
    testid: 'tab-notifications',
  },
  { to: { name: 'settings-webhooks' }, label: 'webhooks.title', testid: 'tab-webhooks' },
  { to: { name: 'settings-billing' }, label: 'settings.billing.title', testid: 'tab-billing' },
  { to: { name: 'settings-branding' }, label: 'branding.title', testid: 'tab-branding' },
  {
    to: { name: 'settings-organizations' },
    label: 'organizations.title',
    testid: 'tab-organizations',
  },
] as const

/**
 * No billing page on instances without billing (and not before the plan is known); organizations
 * only for their members and where one can be created.
 */
const tabs = computed(() =>
  allTabs.filter((tab) => {
    if (tab.testid === 'tab-billing') {
      return entitlements.value !== null && entitlements.value.plan !== 'selfhost'
    }
    if (tab.testid === 'tab-organizations') {
      const mine = organizations.data.value
      return mine !== undefined && (mine.canCreate || mine.items.length > 0)
    }
    return true
  }),
)
</script>

<template>
  <div class="mx-auto flex max-w-3xl flex-col gap-6">
    <PageHeader :title="t('nav.settings')" :description="t('settings.description')" />
    <nav :aria-label="t('nav.settings')" class="overflow-x-auto border-b border-border">
      <ul class="flex gap-6">
        <li v-for="tab in tabs" :key="tab.testid">
          <RouterLink
            :to="tab.to"
            :data-testid="tab.testid"
            class="inline-flex h-11 items-center border-b-2 border-transparent text-sm font-medium whitespace-nowrap text-on-surface-muted transition-colors hover:border-border-strong hover:text-on-surface focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-focus"
            exact-active-class="!border-primary !text-on-surface"
          >
            {{ t(tab.label) }}
          </RouterLink>
        </li>
      </ul>
    </nav>
    <RouterView />
  </div>
</template>
