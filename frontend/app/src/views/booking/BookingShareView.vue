<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { Copy } from '@lucide/vue'
import { UiAlert, UiButton, useToast } from '@scalenderplus/ui'
import SettingsCard from '@/components/SettingsCard.vue'
import { useCurrentBookingPage } from '@/composables/currentBookingPage'
import { embedSnippet, iframeSnippet } from '@/lib/bookingPage'

/** The public link and the code for the owner's website. */
const { t } = useI18n()
const toast = useToast()
const { page } = useCurrentBookingPage()

const items = computed(
  () =>
    [
      { id: 'link', text: page.value.url },
      { id: 'script', text: embedSnippet(page.value) },
      { id: 'iframe', text: iframeSnippet(page.value) },
    ] as const,
)

async function copy(text: string) {
  try {
    await navigator.clipboard.writeText(text)
    toast.success(t('common.copied'))
  } catch {
    toast.error(t('groups.invites.copyFailed'))
  }
}
</script>

<template>
  <div class="flex flex-col gap-6">
    <UiAlert v-if="!page.active" variant="warning">{{ t('bookingPages.share.inactive') }}</UiAlert>
    <SettingsCard
      v-for="item in items"
      :key="item.id"
      :title="t(`bookingPages.share.${item.id}`)"
      :description="t(`bookingPages.share.${item.id}Hint`)"
    >
      <div class="flex flex-col items-start gap-3">
        <pre
          class="w-full rounded-lg bg-surface-muted p-3 text-sm break-all whitespace-pre-wrap"
          :data-testid="`booking-share-${item.id}`"
        ><code>{{ item.text }}</code></pre>
        <UiButton
          variant="secondary"
          size="sm"
          :aria-label="`${t('common.copy')}: ${t(`bookingPages.share.${item.id}`)}`"
          @click="copy(item.text)"
        >
          <Copy class="size-4" aria-hidden="true" />{{ t('common.copy') }}
        </UiButton>
      </div>
    </SettingsCard>
  </div>
</template>
