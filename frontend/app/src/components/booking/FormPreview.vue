<script setup lang="ts">
import { computed, nextTick, provide, ref, toRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { CircleCheck } from '@lucide/vue'
import type { BookingFileLimitsResponse } from '@scalendarplus/api-client'
import { UiAlert, UiButton } from '@scalendarplus/ui'
import { provideGuestLocale } from '@/composables/guestI18n'
import type { Locale } from '@/i18n'
import {
  emptyAnswers,
  validateAnswers,
  type AnswerErrors,
  type AnswerValues,
} from '@/lib/bookingAnswers'
import { defaultFileLimits, fileUploads } from '@/lib/bookingFiles'
import { previewFields, type FormDraft } from '@/lib/bookingForm'

import AnswerFields from './AnswerFields.vue'

/** The form as guests get it while it is edited, unsaved changes included. It can be filled in. */
const props = defineProps<{
  form: FormDraft
  locale: Locale
  language: Locale
  files: BookingFileLimitsResponse | null | undefined
}>()
const { t } = useI18n()
provideGuestLocale(toRef(props, 'locale'))
// Nothing leaves the browser.
provide(fileUploads, {
  limits: () => props.files ?? defaultFileLimits,
  upload: async (_, file) => ({ token: 'preview', name: file.name, size: file.size }),
})

const fields = computed(() =>
  previewFields(props.form, props.locale, props.language, (type) =>
    t(`bookingPages.fields.types.${type}`, {}, { locale: props.locale }),
  ),
)
const country = computed(() => props.form.defaultCountry || null)

const name = ref('')
const typed = ref<AnswerValues>({})
/** What was filled in stays as long as it fits the field, e.g. not after changing its type. */
const values = computed<AnswerValues>({
  get: () => {
    const empty = emptyAnswers(fields.value, country.value)
    for (const { key, type, options } of fields.value) {
      const value = typed.value[key]
      if (typeof value !== typeof empty[key] || Array.isArray(value) !== Array.isArray(empty[key]))
        continue
      if (type === 'select' && !options?.some((o) => o.key === value)) continue
      empty[key] = value!
    }
    return empty
  },
  set: (value) => (typed.value = value),
})

const errors = ref<AnswerErrors>({})
const accepted = ref(false)
watch([name, values], () => (accepted.value = false))
// Messages belong to the form that was checked.
watch(fields, () => (errors.value = {}))

const root = ref<HTMLFormElement>()
async function check() {
  errors.value = validateAnswers(name.value, fields.value, values.value, country.value)
  accepted.value = Object.keys(errors.value).length === 0
  await nextTick()
  root.value?.querySelector<HTMLElement>('[aria-invalid="true"]')?.focus()
}
function clear() {
  name.value = ''
  typed.value = {}
  errors.value = {}
}
</script>

<template>
  <form
    ref="root"
    novalidate
    :lang="locale"
    class="flex flex-col gap-5"
    data-testid="booking-preview"
    @submit.prevent="check"
  >
    <AnswerFields
      v-model:name="name"
      v-model:values="values"
      v-model:errors="errors"
      :fields="fields"
      :default-country="country"
      testid="preview"
    />
    <div aria-live="polite">
      <UiAlert v-if="accepted" variant="success" data-testid="booking-preview-ok">
        <template #icon><CircleCheck aria-hidden="true" /></template>
        {{ t('bookingPages.preview.ok') }}
      </UiAlert>
    </div>
    <div class="flex flex-wrap gap-2">
      <UiButton type="submit" variant="secondary" data-testid="booking-preview-check">
        {{ t('bookingPages.preview.check') }}
      </UiButton>
      <UiButton variant="ghost" @click="clear">{{ t('bookingPages.preview.reset') }}</UiButton>
    </div>
  </form>
</template>
