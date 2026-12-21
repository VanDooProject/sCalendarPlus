<script setup lang="ts">
import { computed, nextTick, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type {
  BookingFieldEntry,
  BookingSlotResponse,
  CreatedBookingResponse,
  PublicBookingPageResponse,
} from '@scalenderplus/api-client'
import {
  UiButton,
  UiCheckbox,
  UiField,
  UiInput,
  UiNativeSelect,
  UiTextarea,
} from '@scalenderplus/ui'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import { ApiError, call } from '@/lib/apiError'
import {
  addressTouched,
  answersBody,
  apiAnswerErrors,
  isAddress,
  validateAnswers,
  type AddressValue,
  type AnswerErrors,
  type AnswerValues,
} from '@/lib/bookingAnswers'
import { errorMessage, isApiError } from '@/lib/errorMessages'
import AddressFields from './AddressFields.vue'

/** The page's form with the guest's name; books the chosen time. */
const props = defineProps<{
  page: PublicBookingPageResponse
  chosen: BookingSlotResponse
  timeZone: string
}>()
const emit = defineEmits<{ booked: [result: CreatedBookingResponse]; taken: [] }>()
/** Kept by the parent, so choosing another time loses nothing. */
const name = defineModel<string>('name', { required: true })
const values = defineModel<AnswerValues>('values', { required: true })
const { t, locale } = useI18n()

const form = ref<HTMLFormElement>()
const errors = ref<AnswerErrors>({})
const formError = ref<string | null>(null)
const pending = ref(false)

const message = (path: string) => {
  const error = errors.value[path]
  return error ? t(`booking.errors.${error.key}`, error.params ?? {}) : null
}
const messages = (path: string) => {
  const text = message(path)
  return text ? [text] : []
}
const addressErrors = (key: string) => {
  const root = `answers.${key}`
  return Object.fromEntries(
    Object.keys(errors.value)
      .filter((path) => path === root || path.startsWith(`${root}.`))
      .map((path) => [path.slice(root.length + 1), message(path)!]),
  )
}

/** A changed answer drops its message. */
function set(field: BookingFieldEntry, value: AnswerValues[string]) {
  values.value = { ...values.value, [field.key]: value }
  const root = `answers.${field.key}`
  errors.value = Object.fromEntries(
    Object.entries(errors.value).filter(([path]) => path !== root && !path.startsWith(`${root}.`)),
  )
}

const textValue = (field: BookingFieldEntry) => String(values.value[field.key] ?? '')
const label = (field: BookingFieldEntry) =>
  field.required ? field.label : `${field.label} (${t('booking.optional')})`

const inputs: Record<string, Record<string, string>> = {
  email: { type: 'email', autocomplete: 'email', maxlength: '254' },
  phone: { type: 'tel', autocomplete: 'tel', maxlength: '40' },
  url: { type: 'url', autocomplete: 'url', placeholder: 'https://' },
  date: { type: 'date' },
  number: { inputmode: 'decimal' },
}
const attributes = (field: BookingFieldEntry) =>
  inputs[field.type] ?? { maxlength: String(field.maxLength ?? 500) }
const hint = (field: BookingFieldEntry) =>
  field.help ??
  (field.type === 'phone' && !props.page.defaultCountry ? t('booking.phoneHint') : undefined)

/** Billing addresses offer to copy the first other address that is filled in. */
const copySource = computed(() =>
  props.page.fields.find(
    (f) => f.type === 'address' && addressTouched(values.value[f.key] as AddressValue),
  ),
)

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
          start: props.chosen.start,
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
    if (isApiError(error, 'conflict')) return emit('taken')
    if (error instanceof ApiError) {
      const answered = apiAnswerErrors(error.fieldErrors, fields)
      if (Object.keys(answered).length > 0) return showErrors(answered)
    }
    formError.value = isApiError(error, 'validation_failed')
      ? t('booking.formChanged')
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
    <UiField :label="t('booking.name')" :errors="messages('name')" required>
      <UiInput v-model="name" autocomplete="name" maxlength="200" data-testid="booking-name" />
    </UiField>

    <template v-for="field in page.fields" :key="field.key">
      <AddressFields
        v-if="isAddress(field.type)"
        :id="`booking-${field.key}`"
        :model-value="values[field.key] as AddressValue"
        :legend="field.label"
        :hint="field.help ?? undefined"
        :billing="field.type === 'billing_address'"
        :required="field.required"
        :errors="addressErrors(field.key)"
        :copy-from="
          field.type === 'billing_address' && copySource
            ? (values[copySource.key] as AddressValue)
            : undefined
        "
        :copy-label="copySource ? t('booking.address.copy', { label: copySource.label }) : ''"
        @update:model-value="set(field, $event)"
      />
      <UiCheckbox
        v-else-if="field.type === 'checkbox'"
        :model-value="values[field.key] === true"
        :label="label(field)"
        :description="field.help ?? undefined"
        :errors="messages(`answers.${field.key}`)"
        :data-testid="`booking-${field.key}`"
        @update:model-value="set(field, $event === true)"
      />
      <UiField
        v-else
        :label="label(field)"
        :hint="hint(field)"
        :errors="messages(`answers.${field.key}`)"
        :required="field.required"
      >
        <UiTextarea
          v-if="field.type === 'textarea'"
          :model-value="textValue(field)"
          :maxlength="field.maxLength ?? 5000"
          rows="4"
          :data-testid="`booking-${field.key}`"
          @update:model-value="set(field, $event)"
        />
        <UiNativeSelect
          v-else-if="field.type === 'select'"
          :model-value="textValue(field)"
          :options="(field.options ?? []).map((value) => ({ value, label: value }))"
          :placeholder="t('booking.choose')"
          :data-testid="`booking-${field.key}`"
          @update:model-value="set(field, $event)"
        />
        <UiInput
          v-else
          :model-value="textValue(field)"
          v-bind="attributes(field)"
          :data-testid="`booking-${field.key}`"
          @update:model-value="set(field, $event)"
        />
      </UiField>
    </template>

    <UiButton type="submit" size="lg" block :loading="pending" data-testid="booking-submit">
      {{ t('booking.submit') }}
    </UiButton>
  </form>
</template>
