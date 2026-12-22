<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { Copy, ExternalLink, KeyRound } from '@lucide/vue'
import { UiAlert, UiButton, useToast } from '@scalenderplus/ui'
import type { IssuedShareLink } from '@/composables/feeds'
import { widgetIframe, widgetSnippet, widgetUrl } from '@/lib/embeddedCalendar'

/** The code of a new website link, shown once: it contains the link's secret. */
const props = defineProps<{ link: IssuedShareLink }>()

const { t } = useI18n()
const toast = useToast()

const title = computed(() => props.link.shareLink.label ?? t('calendar.title'))
const items = computed(
  () =>
    [
      { id: 'code', text: widgetSnippet(props.link, title.value) },
      { id: 'iframe', text: widgetIframe(props.link, title.value) },
    ] as const,
)

async function copy(text: string) {
  try {
    await navigator.clipboard.writeText(text)
    toast.success(t('common.copied'))
  } catch {
    toast.error(t('feeds.reveal.copyFailed'))
  }
}
</script>

<template>
  <div class="flex flex-col gap-5" data-testid="embed-reveal">
    <UiAlert variant="warning">
      <template #icon><KeyRound aria-hidden="true" /></template>
      {{ t('shareLinks.embed.once') }}
    </UiAlert>
    <section v-for="item in items" :key="item.id" class="flex flex-col items-start gap-2">
      <h3 class="text-sm font-medium">{{ t(`shareLinks.embed.${item.id}`) }}</h3>
      <p class="text-sm text-on-surface-muted">{{ t(`shareLinks.embed.${item.id}Hint`) }}</p>
      <pre
        class="w-full rounded-lg bg-surface-muted p-3 text-xs break-all whitespace-pre-wrap"
        :data-testid="`embed-${item.id}`"
      ><code>{{ item.text }}</code></pre>
      <UiButton
        variant="secondary"
        size="sm"
        :aria-label="`${t('common.copy')}: ${t(`shareLinks.embed.${item.id}`)}`"
        :data-testid="`embed-${item.id}-copy`"
        @click="copy(item.text)"
      >
        <Copy class="size-4" aria-hidden="true" />{{ t('common.copy') }}
      </UiButton>
    </section>
    <UiButton as-child variant="ghost" size="sm" class="self-start">
      <a :href="widgetUrl(link)" target="_blank" rel="noopener" data-testid="embed-preview">
        <ExternalLink class="size-4" aria-hidden="true" />{{ t('shareLinks.embed.preview') }}
      </a>
    </UiButton>
  </div>
</template>
