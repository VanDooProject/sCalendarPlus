<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { Copy } from '@lucide/vue'
import { UiButton, useToast } from '@scalendarplus/ui'

/** A text to copy: a link, a value or code. */
const props = defineProps<{
  label: string
  text: string
  testId: string
  showLabel?: boolean
  hint?: string
}>()

const { t } = useI18n()
const toast = useToast()

async function copy() {
  try {
    await navigator.clipboard.writeText(props.text)
    toast.success(t('common.copied'))
  } catch {
    toast.error(t('groups.invites.copyFailed'))
  }
}
</script>

<template>
  <div class="flex flex-col items-start gap-3">
    <h3 v-if="showLabel" class="text-sm font-medium">{{ label }}</h3>
    <p v-if="hint" class="text-sm text-on-surface-muted">{{ hint }}</p>
    <pre
      class="w-full rounded-lg bg-surface-muted p-3 text-sm break-all whitespace-pre-wrap"
      :data-testid="testId"
    ><code>{{ text }}</code></pre>
    <UiButton
      variant="secondary"
      size="sm"
      :aria-label="`${t('common.copy')}: ${label}`"
      @click="copy"
    >
      <Copy class="size-4" aria-hidden="true" />{{ t('common.copy') }}
    </UiButton>
  </div>
</template>
