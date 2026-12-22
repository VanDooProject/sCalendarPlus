<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { Check, Copy } from '@lucide/vue'
import { UiButton, UiField, UiInput } from '@scalendarplus/ui'

/** A read-only value with a copy button. */
const props = defineProps<{ label: string; value: string; testid: string }>()

const { t } = useI18n()
const copied = ref(false)
const copyFailed = ref(false)

async function copy() {
  copyFailed.value = false
  try {
    await navigator.clipboard.writeText(props.value)
    copied.value = true
    setTimeout(() => (copied.value = false), 2000)
  } catch {
    // Clipboard unavailable (permissions): the value stays selectable in the field.
    copyFailed.value = true
  }
}
</script>

<template>
  <div class="flex items-end gap-2">
    <UiField
      :label="label"
      :hint="copyFailed ? t('feeds.reveal.copyFailed') : undefined"
      class="min-w-0 flex-1"
    >
      <UiInput
        :model-value="value"
        readonly
        class="font-mono text-xs"
        :data-testid="testid"
        @focus="($event.target as HTMLInputElement).select()"
      />
    </UiField>
    <UiButton
      variant="secondary"
      :aria-label="`${copied ? t('common.copied') : t('common.copy')}: ${label}`"
      :data-testid="`${testid}-copy`"
      @click="copy"
    >
      <Check v-if="copied" class="size-4" aria-hidden="true" />
      <Copy v-else class="size-4" aria-hidden="true" />
      {{ copied ? t('common.copied') : t('common.copy') }}
    </UiButton>
  </div>
</template>
