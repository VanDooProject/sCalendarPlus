<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { Menu, CloudOff, EyeOff } from '@lucide/vue'
import { UiButton, UiSheet, UiSpinner } from '@scalendarplus/ui'
import AppSidebar from '@/components/AppSidebar.vue'
import BrandMark from '@/components/BrandMark.vue'
import AccountDeletionBanner from '@/components/AccountDeletionBanner.vue'
import EmailVerificationBanner from '@/components/EmailVerificationBanner.vue'
import EmptyState from '@/components/EmptyState.vue'
import EventSearch from '@/components/calendar/EventSearch.vue'
import OfflineAgenda from '@/components/calendar/OfflineAgenda.vue'
import EnvironmentBadge from '@/components/EnvironmentBadge.vue'
import LegalLinks from '@/components/LegalLinks.vue'
import LocaleMenu from '@/components/LocaleMenu.vue'
import NotificationMenu from '@/components/NotificationMenu.vue'
import OnboardingChecklist from '@/components/onboarding/OnboardingChecklist.vue'
import SkipLink from '@/components/SkipLink.vue'
import ThemeMenu from '@/components/ThemeMenu.vue'
import TrialEndingBanner from '@/components/TrialEndingBanner.vue'
import TrialNotice from '@/components/TrialNotice.vue'
import UserMenu from '@/components/UserMenu.vue'
import { useLoadState } from '@/composables/loadState'
import { useOfflineAgendaSync } from '@/composables/offlineAgenda'
import { claimPushSubscription } from '@/composables/push'
import { useEmailVerified, useSession } from '@/composables/session'
import { useQuickHide } from '@/composables/quickHide'
import { useBrand } from '@/config'
import { readOfflineAgenda } from '@/lib/offlineAgenda'

const { t } = useI18n()
const { query, user } = useSession()
const sessionState = useLoadState(query)
const verified = useEmailVerified()
const brand = useBrand()
const quickHide = useQuickHide()
const drawerOpen = ref(false)

watch(
  () => user.value?.id,
  (id) => {
    if (id) void claimPushSubscription()
  },
  { immediate: true },
)
useOfflineAgendaSync()
const offlineAgenda = computed(() => (sessionState.failed.value ? readOfflineAgenda() : null))
/** An app opened offline goes on by itself once the connection is back. */
function onOnline() {
  if (sessionState.failed.value) void query.refetch()
}
onMounted(() => window.addEventListener('online', onOnline))
onBeforeUnmount(() => window.removeEventListener('online', onOnline))
</script>

<template>
  <SkipLink />
  <div class="flex min-h-dvh">
    <aside
      class="sticky top-0 hidden h-dvh w-64 shrink-0 border-r border-border bg-surface-muted lg:block"
      data-testid="sidebar"
    >
      <AppSidebar />
    </aside>
    <UiSheet
      v-model:open="drawerOpen"
      :title="t('nav.main')"
      :close-label="t('nav.closeMenu')"
      testid="nav-drawer"
    >
      <AppSidebar @navigate="drawerOpen = false" />
    </UiSheet>

    <div class="flex min-w-0 flex-1 flex-col">
      <header
        class="sticky top-0 z-30 flex h-16 shrink-0 items-center gap-2 border-b border-border bg-surface/85 px-3 backdrop-blur-md sm:px-4 lg:px-8"
      >
        <UiButton
          variant="ghost"
          size="icon"
          class="lg:hidden"
          :aria-label="t('nav.openMenu')"
          :aria-expanded="drawerOpen"
          data-testid="nav-drawer-toggle"
          @click="drawerOpen = true"
        >
          <Menu class="size-5" aria-hidden="true" />
        </UiButton>
        <RouterLink
          :to="{ name: 'calendar' }"
          class="rounded-lg focus-visible:outline-2 focus-visible:outline-focus lg:hidden"
          :class="{ 'max-[359px]:hidden': quickHide.available }"
          :aria-label="brand.name"
        >
          <BrandMark :show-name="false" />
        </RouterLink>
        <div class="ml-auto flex min-w-0 items-center gap-1 sm:gap-2">
          <!-- On phones the header has no room for it next to quick-hide, on the smallest ones not for the logo either. -->
          <TrialNotice v-if="user" :class="{ 'max-sm:hidden': quickHide.available }" />
          <EnvironmentBadge />
          <EventSearch v-if="user" />
          <UiButton
            v-if="quickHide.available && user"
            variant="ghost"
            size="icon"
            :aria-label="t('quickHide.action')"
            :title="t('quickHide.hint')"
            data-testid="quick-hide"
            @click="quickHide.hide()"
          >
            <EyeOff class="size-5" aria-hidden="true" />
          </UiButton>
          <NotificationMenu v-if="user" />
          <!-- No room on phones; signed-in users also find the language in their profile. -->
          <div :class="user && 'hidden sm:block'"><LocaleMenu /></div>
          <ThemeMenu />
          <span class="mx-1 hidden h-6 w-px bg-border sm:block" aria-hidden="true" />
          <UserMenu v-if="user" :user="user" />
        </div>
      </header>

      <EmailVerificationBanner v-if="user && !verified" :email="user.email" />
      <AccountDeletionBanner
        v-if="user?.deletionScheduledFor"
        :purge-at="user.deletionScheduledFor"
      />
      <TrialEndingBanner v-if="user" />

      <main id="main" class="flex-1 px-4 py-6 sm:px-6 lg:px-8 lg:py-8">
        <div v-if="sessionState.loading.value" class="flex justify-center py-24">
          <UiSpinner class="size-8 text-primary" :label="t('common.loading')" />
        </div>
        <OfflineAgenda
          v-else-if="offlineAgenda"
          :agenda="offlineAgenda"
          :retrying="query.isFetching.value"
          heading-level="h1"
          @retry="query.refetch()"
        />
        <EmptyState
          v-else-if="sessionState.failed.value"
          :title="t('errors.apiUnavailableTitle')"
          :description="t('errors.apiUnavailable', { app: brand.name })"
          data-testid="api-unavailable"
        >
          <template #icon><CloudOff aria-hidden="true" /></template>
          <UiButton variant="secondary" :loading="query.isFetching.value" @click="query.refetch()">
            {{ t('common.retry') }}
          </UiButton>
        </EmptyState>
        <template v-else>
          <OnboardingChecklist v-if="user" />
          <RouterView />
        </template>
      </main>
      <footer class="px-4 pb-4 text-center text-xs text-on-surface-muted sm:px-6 lg:px-8">
        <LegalLinks>
          <li>
            <RouterLink
              :to="{ name: 'help-calendar-apps' }"
              class="rounded underline-offset-2 hover:text-on-surface hover:underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-focus"
              data-testid="help-link"
            >
              {{ t('help.calendarApps.title') }}
            </RouterLink>
          </li>
        </LegalLinks>
      </footer>
    </div>
  </div>
</template>
