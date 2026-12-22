<script setup lang="ts">
import { nextTick, provide, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type {
  BookingSlotResponse,
  CreatedBookingResponse,
  PublicBookingPageResponse,
} from '@scalenderplus/api-client'
import { UiButton } from '@scalenderplus/ui'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import { ApiError, call } from '@/lib/apiError'
import {
  answersBody,
  apiAnswerErrors,
  validateAnswers,
  type AnswerErrors,
  type AnswerValues,
} from '@/lib/bookingAnswers'
import { defaultFileLimits, fileUploads, uploadBookingFile } from '@/lib/bookingFiles'
import { errorMessage, isApiError } from '@/lib/errorMessages'
import AnswerFields from './AnswerFields.vue'
import PrivacyNotice from './PrivacyNotice.vue'

/** The page's form with the guest's name; books the chosen time. */
const props = defineProps<{
  page: PublicBookingPageResponse
  /** A free time, or a date of an event with its key. */
  chosen: BookingSlotResponse & { key?: string }
  submitLabel: string
  timeZone: string
}>()
const emit = defineEmits<{ booked: [result: CreatedBookingResponse]; taken: [] }>()
/** Kept by the parent, so choosing another time loses nothing. */
const name = defineModel<string>('name', { required: true })
const values = defineModel<AnswerValues>('values', { required: true })
const { t, locale } = useI18n()

provide(fileUploads, {
  limits: () => props.page.files ?? defaultFileLimits,
  upload: (field, file) => uploadBookingFile(props.page.slug, field, file),
})

const form = ref<HTMLFormElement>()
const errors = ref<AnswerErrors>({})
const formError = ref<string | null>(null)
const pending = ref(false)

async function showErrors(found: AnswerErrors) {
  errors.value = found
  formError.value = t('errors.checkFields')
  await nextTick()
  form.value?.querySelector<HTMLElement>('[aria-invalid="true"]')?.focus()
}

async function submit() {
  formError.value = null
  const { fields, defaultCountry, slug } = props.page
  const found = validateAnswers(name.value, fields, values.value, defaultCountry)
  if (Object.keys(found).length > 0) return showErrors(found)
  errors.value = {}
  pending.value = true
  try {
    const { data } = await call(
      api.POST('/api/v1/public/booking-pages/{slug}/bookings', {
        params: { path: { slug } },
        body: {
          ...(props.chosen.key ? { date: props.chosen.key } : { start: props.chosen.start }),
          name: name.value.trim(),
          // The contract types free-form JSON as an empty object.
          answers: answersBody(fields, values.value) as Record<string, never>,
          locale: locale.value,
          timeZone: props.timeZone,
        },
      }),
    )
    emit('booked', data)
  } catch (error) {
    // A date that is gone (404) is as unavailable as a full one.
    if (isApiError(error, 'conflict') || (props.chosen.key && isApiError(error, 'not_found')))
      return emit('taken')
    if (error instanceof ApiError) {
      const answered = apiAnswerErrors(error.fieldErrors, fields)
      if (Object.keys(answered).length > 0) return showErrors(answered)
    }
    formError.value = isApiError(error, 'validation_failed')
      ? t('booking.formChanged')
      : isApiError(error, 'service_unavailable')
        ? t('booking.notBooked')
        : isApiError(error, 'rate_limited')
          ? t('booking.tooMany')
          : errorMessage(t, error)
  } finally {
    pending.value = false
  }
}
</script>

<template>
  <form
    ref="form"
    class="flex flex-col gap-5"
    novalidate
    data-testid="booking-form"
    @submit.prevent="submit"
  >
    <FormAlert :message="formError" />
    <AnswerFields
      v-model:name="name"
      v-model:values="values"
      v-model:errors="errors"
      :fields="page.fields"
      :default-country="page.defaultCountry"
      testid="booking"
    />
    <PrivacyNotice :privacy="page.privacy" :file-days="page.files?.days" />
    <UiButton type="submit" size="lg" block :loading="pending" data-testid="booking-submit">
      {{ submitLabel }}
    </UiButton>
  </form>
</template>
