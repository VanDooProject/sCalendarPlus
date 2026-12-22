<script setup lang="ts">
import { ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQueryClient } from '@tanstack/vue-query'
import { UiButton, UiCheckbox, UiDialog, UiField, UiInput, useToast } from '@scalenderplus/ui'
import type { ApprovalResponse } from '@scalenderplus/api-client'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import { useForm, useValidators } from '@/composables/form'
import { importKeys } from '@/composables/webImports'
import { call } from '@/lib/apiError'
import { endBeforeStart, eventTimes, eventValues, type EventFormValues } from '@/lib/eventForm'

/** Corrects an imported entry before it is accepted. */
const props = defineProps<{ item: ApprovalResponse | null }>()
const open = defineModel<boolean>('open', { default: false })

const { t } = useI18n()
const toast = useToast()
const queryClient = useQueryClient()
const rules = useValidators()
const formRef = ref<HTMLFormElement>()

const valuesOf = (item: ApprovalResponse | null): EventFormValues =>
  item
    ? eventValues({ ...item.proposed, calendarId: item.calendar.id }, 'UTC')
    : {
        title: '',
        calendarId: '',
        allDay: false,
        startDate: '',
        startTime: '',
        endDate: '',
        endTime: '',
        timeZone: 'UTC',
        location: '',
        description: '',
      }
const form = useForm<EventFormValues>(valuesOf(props.item), {
  formRef,
  validate: (v) => ({
    title: rules.required(v.title),
    endDate: endBeforeStart(v) ? t('event.form.endBeforeStart') : undefined,
  }),
})
let before = ''
watch(open, (isOpen) => {
  if (!isOpen) return
  form.reset(valuesOf(props.item))
  before = JSON.stringify(eventTimes(form.values))
})

async function submit() {
  const item = props.item
  if (!item) return
  const ok = await form.submit(async (v) => {
    const times = eventTimes(v)
    await call(
      api.PATCH('/api/v1/approvals/{id}', {
        params: { path: { id: item.id }, header: { 'If-Match': item.etag } },
        body: {
          title: v.title.trim(),
          location: v.location.trim(),
          description: v.description.trim(),
          // Unchanged times are left out: the entry's zone may differ from the import's.
          ...(JSON.stringify(times) === before ? {} : times),
        },
      }),
    )
  })
  await queryClient.invalidateQueries({ queryKey: importKeys.approvals })
  if (!ok) return
  open.value = false
  toast.success(t('approvals.edited'))
}

const textareaClass =
  'min-h-20 w-full rounded-lg border border-border-strong bg-surface-raised px-3 py-2 text-base text-on-surface shadow-xs hover:border-on-surface-muted focus:outline-2 focus:-outline-offset-1 focus:outline-focus sm:text-sm'
</script>

<template>
  <UiDialog
    v-model:open="open"
    :title="t('approvals.editTitle')"
    :description="t('approvals.editHint')"
    :close-label="t('common.close')"
    size="lg"
    testid="approval-edit-dialog"
  >
    <form
      id="approval-form"
      ref="formRef"
      data-testid="approval-form-element"
      class="flex flex-col gap-5"
      novalidate
      @submit.prevent="submit"
    >
      <FormAlert :message="form.formError.value" />
      <UiField :label="t('event.form.title')" :errors="form.errors('title')" required>
        <UiInput
          v-model="form.values.title"
          maxlength="500"
          autocomplete="off"
          data-testid="approval-title"
        />
      </UiField>
      <UiCheckbox v-model="form.values.allDay" :label="t('event.form.allDay')" />
      <div class="grid grid-cols-1 gap-4 sm:grid-cols-2">
        <UiField :label="t('event.form.startDate')">
          <UiInput v-model="form.values.startDate" type="date" data-testid="approval-start-date" />
        </UiField>
        <UiField v-if="!form.values.allDay" :label="t('event.form.startTime')">
          <UiInput v-model="form.values.startTime" type="time" />
        </UiField>
        <UiField :label="t('event.form.endDate')" :errors="form.errors('endDate')">
          <UiInput v-model="form.values.endDate" type="date" data-testid="approval-end-date" />
        </UiField>
        <UiField v-if="!form.values.allDay" :label="t('event.form.endTime')">
          <UiInput v-model="form.values.endTime" type="time" />
        </UiField>
      </div>
      <UiField :label="t('event.form.location')">
        <UiInput v-model="form.values.location" maxlength="500" autocomplete="off" />
      </UiField>
      <UiField id="approval-description" :label="t('event.form.description')">
        <textarea
          id="approval-description"
          v-model="form.values.description"
          rows="3"
          maxlength="10000"
          :class="textareaClass"
        />
      </UiField>
    </form>
    <template #footer>
      <UiButton variant="ghost" @click="open = false">{{ t('common.cancel') }}</UiButton>
      <UiButton
        type="submit"
        form="approval-form"
        :loading="form.pending.value"
        data-testid="approval-save"
      >
        {{ t('common.save') }}
      </UiButton>
    </template>
  </UiDialog>
</template>
