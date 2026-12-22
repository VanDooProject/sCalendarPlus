<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { ExternalLink, KeyRound } from '@lucide/vue'
import { UiAlert, UiButton } from '@scalenderplus/ui'
import WebsiteCode from '@/components/WebsiteCode.vue'
import type { IssuedShareLink } from '@/composables/feeds'
import { widgetIframe, widgetSnippet, widgetUrl, widgetWixElement } from '@/lib/embeddedCalendar'

/** The code of a new website link, shown once: it contains the link's secret. */
const props = defineProps<{ link: IssuedShareLink }>()

const { t } = useI18n()

const title = computed(() => props.link.shareLink.label ?? t('calendar.title'))
</script>

<template>
  <div class="flex flex-col gap-5" data-testid="embed-reveal">
    <UiAlert variant="warning">
      <template #icon><KeyRound aria-hidden="true" /></template>
      {{ t('shareLinks.embed.once') }}
    </UiAlert>
    <WebsiteCode
      :code="widgetSnippet(link, title)"
      :wix="widgetWixElement(link)"
      :iframe="widgetIframe(link, title)"
      :link="widgetUrl(link)"
      test-id="embed"
    />
    <UiButton as-child variant="ghost" size="sm" class="self-start">
      <a :href="widgetUrl(link)" target="_blank" rel="noopener" data-testid="embed-preview">
        <ExternalLink class="size-4" aria-hidden="true" />{{ t('shareLinks.embed.preview') }}
      </a>
    </UiButton>
  </div>
</template>
