<script setup lang="ts">
import { computed } from 'vue'
import type { BookingFieldEntry } from '@scalenderplus/api-client'
import { UiCheckbox, UiField, UiInput, UiNativeSelect, UiTextarea } from '@scalenderplus/ui'
import { useGuestI18n } from '@/composables/guestI18n'
import {
  addressTouched,
  askedFields,
  isAddress,
  type AddressValue,
  type AnswerErrors,
  type AnswerValues,
  type UploadedFile,
} from '@/lib/bookingAnswers'
import AddressFields from './AddressFields.vue'
import FileField from './FileField.vue'

/** The guest's name and the fields of the chosen flow; for guests and in the form builder's preview. */
const props = defineProps<{
  fields: readonly BookingFieldEntry[]
  defaultCountry: string | null
  /** Start of ids and test ids, so a page can hold more than one form. */
  testid: string
}>()
const name = defineModel<string>('name', { required: true })
const values = defineModel<AnswerValues>('values', { required: true })
const errors = defineModel<AnswerErrors>('errors', { required: true })
const { t } = useGuestI18n()

const asked = computed(() => askedFields(props.fields, values.value))

const message = (path: string) => {
  const error = errors.value[path]
  return error ? (error.text ?? t(`booking.errors.${error.key}`, error.params ?? {})) : null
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
  vat_id: { maxlength: '30', autocapitalize: 'characters' },
}
const attributes = (field: BookingFieldEntry) =>
  inputs[field.type] ?? { maxlength: String(field.maxLength ?? 500) }
const hint = (field: BookingFieldEntry) =>
  field.help ??
  (field.type === 'phone' && !props.defaultCountry
    ? t('booking.phoneHint')
    : field.type === 'vat_id'
      ? t('booking.address.vatIdHint')
      : undefined)

/** Billing addresses offer to copy the first other address that is filled in. */
const copySource = computed(() =>
  asked.value.find(
    (f) => f.type === 'address' && addressTouched(values.value[f.key] as AddressValue),
  ),
)
</script>

<template>
  <div class="flex flex-col gap-5">
    <UiField :label="t('booking.name')" :errors="messages('name')" required>
      <UiInput v-model="name" autocomplete="name" maxlength="200" :data-testid="`${testid}-name`" />
    </UiField>

    <template v-for="field in asked" :key="field.key">
      <AddressFields
        v-if="isAddress(field.type)"
        :id="`${testid}-${field.key}`"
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
        :error="messages(`answers.${field.key}`).join(' ') || undefined"
        :data-testid="`${testid}-${field.key}`"
        @update:model-value="set(field, $event === true)"
      />
      <FileField
        v-else-if="field.type === 'file'"
        :model-value="values[field.key] as UploadedFile[]"
        :field="field"
        :label="label(field)"
        :errors="messages(`answers.${field.key}`)"
        :testid="`${testid}-${field.key}`"
        @update:model-value="set(field, $event)"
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
          :data-testid="`${testid}-${field.key}`"
          @update:model-value="set(field, $event)"
        />
        <UiNativeSelect
          v-else-if="field.type === 'select'"
          :model-value="textValue(field)"
          :options="(field.options ?? []).map((o) => ({ value: o.key, label: o.label }))"
          :placeholder="t('booking.choose')"
          :data-testid="`${testid}-${field.key}`"
          @update:model-value="set(field, $event)"
        />
        <UiInput
          v-else
          :model-value="textValue(field)"
          v-bind="attributes(field)"
          :data-testid="`${testid}-${field.key}`"
          @update:model-value="set(field, $event)"
        />
      </UiField>
    </template>
  </div>
</template>
