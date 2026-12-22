<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import BrandMark from '@/components/BrandMark.vue'
import EnvironmentBadge from '@/components/EnvironmentBadge.vue'
import LegalLinks from '@/components/LegalLinks.vue'
import LocaleMenu from '@/components/LocaleMenu.vue'
import SkipLink from '@/components/SkipLink.vue'
import ThemeMenu from '@/components/ThemeMenu.vue'
import GuestFooter from '@/components/booking/GuestFooter.vue'
import { useGuestLook } from '@/composables/guestLook'
import { useTheme } from '@/composables/theme'

/** Pages for guests without an account: booking and their appointment. */
const { t } = useI18n()
const look = useGuestLook()
const { isForced } = useTheme()
</script>

<template>
  <SkipLink />
  <div class="flex min-h-dvh flex-col">
    <header class="flex h-16 items-center justify-between gap-2 px-4 sm:px-6">
      <!-- Nothing while it loads: a customer's page never flashes another name. -->
      <BrandMark v-if="look !== undefined" :brand="look?.brand" />
      <span v-else />
      <div class="flex items-center gap-1 sm:gap-2">
        <EnvironmentBadge />
        <LocaleMenu />
        <ThemeMenu v-if="!isForced" />
      </div>
    </header>
    <main id="main" class="flex flex-1 items-start justify-center px-4 pt-4 pb-16 sm:pt-10">
      <div
        class="w-full max-w-3xl rounded-2xl border border-border bg-surface-raised p-5 shadow-raised sm:p-8"
      >
        <RouterView />
      </div>
    </main>
    <footer class="space-y-2 px-4 pb-6 text-center text-xs text-on-surface-muted">
      <GuestFooter />
      <!-- A customer's page has their imprint instead of ours. -->
      <template v-if="look !== undefined && !look?.brand">
        <p>{{ t('app.tagline') }}</p>
        <LegalLinks />
      </template>
    </footer>
  </div>
</template>
