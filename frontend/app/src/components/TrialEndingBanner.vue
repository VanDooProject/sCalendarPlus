<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { Hourglass, X } from '@lucide/vue'
import { useEntitlements, useTrialDaysLeft } from '@/composables/entitlements'

/**
 * Announces the end of the reverse trial during its last week, like the reminder email
 * (`TrialReminderJobHandler.DaysBefore`). Hidden for good once dismissed (per trial end).
 */
const daysBefore = 7
const storageKey = 'scal.trialEnding.dismissed'

const { t, locale } = useI18n()
const { entitlements } = useEntitlements()
const daysLeft = useTrialDaysLeft(entitlements)

function readDismissed(): string | null {
  try {
    return localStorage.getItem(storageKey)
  } catch {
    return null
  }
}
const dismissed = ref(readDismissed())

const trialEndsAt = computed(() => entitlements.value?.trialEndsAt ?? null)
const visible = computed(
  () =>
    daysLeft.value !== null &&
    daysLeft.value <= daysBefore &&
    dismissed.value !== trialEndsAt.value,
)
const date = computed(() =>
  trialEndsAt.value
    ? new Intl.DateTimeFormat(locale.value, { dateStyle: 'long' }).format(
        new Date(trialEndsAt.value),
      )
    : '',
)

function dismiss() {
  dismissed.value = trialEndsAt.value
  try {
    if (trialEndsAt.value) localStorage.setItem(storageKey, trialEndsAt.value)
  } catch {
    // Storage blocked: hidden until the next reload.
  }
}
</script>

<template>
  <div
    v-if="visible"
    class="flex items-start gap-2 border-b border-on-info-soft/15 bg-info-soft px-4 py-2.5 text-sm text-on-info-soft lg:px-8"
    data-testid="trial-ending-banner"
  >
    <Hourglass class="mt-0.5 size-4 shrink-0" aria-hidden="true" />
    <p class="flex-1">{{ t('trial.ending', { date }) }}</p>
    <button
      type="button"
      class="grid size-6 shrink-0 place-items-center rounded-md hover:bg-on-info-soft/10 focus-visible:outline-2 focus-visible:outline-focus"
      :aria-label="t('trial.endingDismiss')"
      data-testid="trial-ending-dismiss"
      @click="dismiss"
    >
      <X class="size-4" aria-hidden="true" />
    </button>
  </div>
</template>
