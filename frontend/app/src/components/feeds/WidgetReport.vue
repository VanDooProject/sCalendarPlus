<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { UiAlert, UiButton, UiField, UiInput, UiSelect } from '@scalenderplus/ui'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import { call } from '@/lib/apiError'
import { errorMessage, isApiError } from '@/lib/errorMessages'

/** A visitor's report about an embedded calendar, for the operator of this instance. */
const props = defineProps<{ token: string }>()

const { t } = useI18n()
const reasons = ['spam', 'phishing', 'illegal', 'other'] as const
const reason = ref<string>('spam')
const message = ref('')
const email = ref('')
const sending = ref(false)
const sent = ref(false)
const error = ref<string | null>(null)
const options = computed(() =>
  reasons.map((r) => ({ value: r as string, label: t(`widget.report.reasons.${r}`) })),
)

async function send() {
  sending.value = true
  error.value = null
  try {
    await call(
      api.POST('/api/v1/embed/calendar/report', {
        params: { header: { 'X-Share-Token': props.token } },
        body: {
          reason: reason.value,
          ...(message.value.trim() ? { message: message.value.trim() } : {}),
          ...(email.value.trim() ? { contactEmail: email.value.trim() } : {}),
        },
      }),
    )
    sent.value = true
  } catch (e) {
    error.value = isApiError(e, 'validation_failed') ? t('errors.checkFields') : errorMessage(t, e)
  } finally {
    sending.value = false
  }
}
</script>

<template>
  <UiAlert v-if="sent" variant="success" role="status" data-testid="widget-report-done">
    {{ t('widget.report.done') }}
  </UiAlert>
  <form
    v-else
    class="flex max-w-lg flex-col gap-4"
    novalidate
    data-testid="widget-report-form"
    @submit.prevent="send"
  >
    <p class="text-sm text-on-surface-muted">
      {{ t('widget.report.text', { name: t('app.name') }) }}
    </p>
    <FormAlert :message="error" />
    <UiField :label="t('widget.report.reason')">
      <UiSelect v-model="reason" :options="options" testid="widget-report-reason" />
    </UiField>
    <UiField :label="t('widget.report.message')">
      <UiInput v-model="message" maxlength="2000" data-testid="widget-report-message" />
    </UiField>
    <UiField :label="t('widget.report.email')" :hint="t('widget.report.emailHint')">
      <UiInput
        v-model="email"
        type="email"
        maxlength="254"
        autocomplete="email"
        data-testid="widget-report-email"
      />
    </UiField>
    <UiButton type="submit" class="self-start" :loading="sending" data-testid="widget-report-send">
      {{ t('widget.report.submit') }}
    </UiButton>
  </form>
</template>
