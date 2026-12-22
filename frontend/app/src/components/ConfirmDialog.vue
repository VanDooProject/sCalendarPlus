<script setup lang="ts">
import { ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { UiButton, UiDialog } from '@scalendarplus/ui'
import FormAlert from '@/components/FormAlert.vue'

/** Asks before `action` runs; stays open with the message when it fails. */
const props = defineProps<{
  title: string
  description: string
  submitLabel: string
  action: () => Promise<unknown>
  errorMessage: (error: unknown) => string
}>()
const open = defineModel<boolean>('open', { default: false })

const { t } = useI18n()
const pending = ref(false)
const error = ref<string | null>(null)
watch(open, (isOpen) => {
  if (isOpen) error.value = null
})

async function submit() {
  pending.value = true
  error.value = null
  try {
    await props.action()
    open.value = false
  } catch (e) {
    error.value = props.errorMessage(e)
  } finally {
    pending.value = false
  }
}
</script>

<template>
  <UiDialog
    v-model:open="open"
    :title="title"
    :description="description"
    :close-label="t('common.close')"
    testid="confirm-dialog"
  >
    <FormAlert :message="error" />
    <template #footer>
      <UiButton variant="ghost" @click="open = false">{{ t('common.cancel') }}</UiButton>
      <UiButton variant="danger" :loading="pending" data-testid="confirm-submit" @click="submit">
        {{ submitLabel }}
      </UiButton>
    </template>
  </UiDialog>
</template>
