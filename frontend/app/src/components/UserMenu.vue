<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { ListChecks, LogOut, ShieldCheck, UserRound } from '@lucide/vue'
import { UiMenu, UiMenuItem, UiMenuSeparator, useToast } from '@scalendarplus/ui'
import type { MeResponse } from '@scalendarplus/api-client'
import { reopenOnboarding } from '@/composables/onboarding'
import { useLogout } from '@/composables/session'
import UserAvatar from './UserAvatar.vue'

const props = defineProps<{ user: MeResponse }>()

const { t } = useI18n()
const router = useRouter()
const toast = useToast()
const logout = useLogout()

/** "Getting started" moves the focus to the checklist: the closing menu must not take it back. */
let reopening = false
function reopen() {
  reopening = true
  reopenOnboarding(props.user.id)
}
function onCloseAutoFocus(event: Event) {
  if (reopening) event.preventDefault()
  reopening = false
}

async function signOut() {
  try {
    await logout.mutateAsync()
  } catch {
    // Still signed in; the query client already showed the error.
    return
  }
  await router.replace({ name: 'login' })
  toast.success(t('auth.logout.done'))
}
</script>

<template>
  <UiMenu testid="user-menu" @close-auto-focus="onCloseAutoFocus">
    <template #trigger>
      <button
        type="button"
        class="flex items-center gap-2 rounded-full p-1 transition-colors hover:bg-surface-hover focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-focus sm:rounded-lg sm:pr-2.5"
        data-testid="user-menu-trigger"
      >
        <UserAvatar :name="user.displayName" />
        <span class="sr-only">{{ t('nav.userMenu', { name: user.displayName }) }}</span>
        <span class="hidden max-w-36 truncate text-sm font-medium sm:block" aria-hidden="true">
          {{ user.displayName }}
        </span>
      </button>
    </template>
    <div class="flex items-center gap-3 px-2.5 py-2">
      <UserAvatar :name="user.displayName" />
      <div class="min-w-0">
        <p class="truncate text-sm font-semibold">{{ user.displayName }}</p>
        <p class="truncate text-xs text-on-surface-muted" data-testid="user-menu-email">
          {{ user.email }}
        </p>
      </div>
    </div>
    <UiMenuSeparator />
    <UiMenuItem as-child>
      <RouterLink :to="{ name: 'settings-profile' }">
        <UserRound aria-hidden="true" />{{ t('settings.profile.title') }}
      </RouterLink>
    </UiMenuItem>
    <UiMenuItem as-child>
      <RouterLink :to="{ name: 'settings-security' }">
        <ShieldCheck aria-hidden="true" />{{ t('settings.security.title') }}
      </RouterLink>
    </UiMenuItem>
    <UiMenuItem data-testid="onboarding-reopen" @select="reopen">
      <ListChecks aria-hidden="true" />{{ t('onboarding.reopen') }}
    </UiMenuItem>
    <UiMenuSeparator />
    <UiMenuItem data-testid="logout" @select="signOut">
      <LogOut aria-hidden="true" />{{ t('auth.logout.action') }}
    </UiMenuItem>
  </UiMenu>
</template>
