<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { UiAlert } from '@scalenderplus/ui'
import CopyBlock from '@/components/CopyBlock.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import WebsiteCode from '@/components/WebsiteCode.vue'
import { useCurrentBookingPage } from '@/composables/currentBookingPage'
import { embedSnippet, iframeSnippet, wixElement } from '@/lib/bookingPage'

/** The public link and how to put the page into the owner's website. */
const { t } = useI18n()
const { page } = useCurrentBookingPage()
</script>

<template>
  <div class="flex flex-col gap-6">
    <UiAlert v-if="!page.active && !page.takenDownAt" variant="warning">{{
      t('bookingPages.share.inactive')
    }}</UiAlert>
    <SettingsCard
      :title="t('bookingPages.share.link')"
      :description="t('bookingPages.share.linkHint')"
    >
      <CopyBlock
        :label="t('bookingPages.share.link')"
        :text="page.url"
        test-id="booking-share-link"
      />
    </SettingsCard>
    <SettingsCard
      :title="t('bookingPages.share.website')"
      :description="t('bookingPages.share.websiteHint')"
    >
      <WebsiteCode
        :code="embedSnippet(page)"
        :wix="wixElement(page)"
        :iframe="iframeSnippet(page)"
        test-id="booking-share"
      />
    </SettingsCard>
  </div>
</template>
