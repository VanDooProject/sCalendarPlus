<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import type { PublicBookingPageResponse } from '@scalenderplus/api-client'

/** What happens to the guest's data, shown before they send it. */
defineProps<{
  privacy: PublicBookingPageResponse['privacy']
  /** Days after the appointment until files are deleted; absent without fields for files. */
  fileDays?: number
}>()
const { t } = useI18n()
</script>

<template>
  <section
    :aria-label="t('booking.privacy.title')"
    class="flex flex-col gap-1.5 text-xs leading-relaxed text-on-surface-muted"
    data-testid="booking-privacy"
  >
    <p>
      {{ t('booking.privacy.purpose') }}
      {{
        privacy.controller
          ? t('booking.privacy.controller', { name: privacy.controller })
          : t('booking.privacy.host')
      }}
    </p>
    <p v-if="privacy.remoteOnly">{{ t('booking.privacy.remote') }}</p>
    <p v-else-if="privacy.nameInEvent || privacy.detailsInEvent">
      {{
        t(
          privacy.nameInEvent && privacy.detailsInEvent
            ? 'booking.privacy.seenBoth'
            : privacy.nameInEvent
              ? 'booking.privacy.seenName'
              : 'booking.privacy.seenAnswers',
        )
      }}
    </p>
    <p>
      {{
        t(privacy.remoteOnly ? 'booking.privacy.deletedRemote' : 'booking.privacy.deleted', {
          count: privacy.guestDataDays,
        })
      }}
      <template v-if="fileDays">
        {{ t('booking.privacy.files', { count: Math.min(fileDays, privacy.guestDataDays) }) }}
      </template>
      <template v-if="privacy.ipDays > 0">
        {{ t('booking.privacy.ip', { count: privacy.ipDays }) }}
      </template>
    </p>
    <p v-if="privacy.policyUrl">
      <a
        :href="privacy.policyUrl"
        target="_blank"
        rel="noopener noreferrer nofollow"
        class="font-medium text-primary underline underline-offset-2"
        >{{ t('booking.privacy.policy') }}</a
      >
    </p>
  </section>
</template>
