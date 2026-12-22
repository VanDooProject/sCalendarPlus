<script setup lang="ts">
import { computed, provide, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { Eye, Pencil } from '@lucide/vue'
import { UiButton, UiCheckbox, UiField, UiNativeSelect } from '@scalenderplus/ui'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import FieldsEditor from '@/components/booking/FieldsEditor.vue'
import FormPreview from '@/components/booking/FormPreview.vue'
import LanguageSwitch from '@/components/booking/LanguageSwitch.vue'
import { useCurrentBookingPage, useSavePage } from '@/composables/currentBookingPage'
import { useDraftForm } from '@/composables/draftForm'
import {
  canTakeFiles,
  formFromResponse,
  formRequest,
  formTexts,
  moveForm,
  validateForm,
  type FormDraft,
} from '@/lib/bookingForm'
import { fromResponse, pageLanguage, toRequest } from '@/lib/bookingPage'
import { countryOptions } from '@/lib/countries'

/** The form builder with a preview: side by side on wide screens, else one or the other. */
const { t, locale } = useI18n()
const { page } = useCurrentBookingPage()
const { savePage } = useSavePage()

const language = computed(() => pageLanguage(page.value))
const initial = computed(() => formFromResponse(page.value))
/** The language the texts are written in and the preview speaks. */
const active = ref(language.value)
const open = ref<number[]>([])

const { draft, dirty, form, pending, formError, message, reset, submit } = useDraftForm<FormDraft>({
  initial: () => initial.value,
  validate: (value) => validateForm(value, language.value),
  // The other settings are sent back as stored.
  save: (value) =>
    savePage(toRequest(fromResponse(page.value), formRequest(value, language.value))),
  control: (member, value) => {
    const [, index, rest] = /^fields\[(\d+)\]\.(\w+)/.exec(member) ?? []
    const field = index && value.fields[Number(index)]
    if (field && rest !== 'key' && rest !== 'translations') return `fields.${field.id}.${rest}`
    return member === 'defaultCountry' ? member : null
  },
  onErrors: (paths) => {
    active.value = language.value
    pane.value = 'edit'
    const ids = paths.flatMap((path) => Number(path.split('.')[1]) || [])
    open.value = [...new Set([...open.value, ...ids])]
  },
})
watch(language, (to, from) => {
  active.value = to
  if (dirty.value) draft.value = moveForm(draft.value, from, to)
})

provide(
  canTakeFiles,
  computed(() => !!page.value.files && !page.value.remoteOnly),
)

const texts = computed(() => formTexts(draft.value))
const countries = computed(() => countryOptions(locale.value))

const panes = [
  { value: 'edit', icon: Pencil, label: 'bookingPages.preview.edit' },
  { value: 'preview', icon: Eye, label: 'bookingPages.preview.title' },
] as const
const pane = ref<'edit' | 'preview'>('edit')
</script>

<template>
  <div class="flex flex-col gap-4">
    <div class="flex flex-wrap items-start justify-between gap-3">
      <LanguageSwitch
        v-model="active"
        :language="language"
        :texts="texts"
        testid="booking-form-language"
      />
    </div>
    <div
      role="group"
      :aria-label="t('bookingPages.tabs.form')"
      class="sticky top-18 z-20 flex gap-1 rounded-lg border border-border bg-surface-muted p-1 xl:hidden"
    >
      <button
        v-for="{ value, icon, label } in panes"
        :key="value"
        type="button"
        :aria-pressed="pane === value"
        :data-testid="`booking-form-${value}`"
        class="flex h-9 flex-1 items-center justify-center gap-2 rounded-md text-sm font-medium text-on-surface-muted focus-visible:outline-2 focus-visible:outline-focus aria-pressed:bg-surface-raised aria-pressed:text-on-surface aria-pressed:shadow-xs"
        @click="pane = value"
      >
        <component :is="icon" class="size-4" aria-hidden="true" />{{ t(label) }}
      </button>
    </div>
    <div class="grid items-start gap-6 xl:grid-cols-[minmax(0,1fr)_minmax(0,26rem)]">
      <form
        ref="form"
        novalidate
        class="min-w-0 flex-col gap-6"
        :class="pane === 'edit' ? 'flex' : 'hidden xl:flex'"
        data-testid="booking-form-editor"
        @submit.prevent="submit"
      >
        <SettingsCard
          :title="t('bookingPages.fields.title')"
          :description="t('bookingPages.fields.description')"
        >
          <div class="flex flex-col gap-6">
            <FieldsEditor
              v-model="draft.fields"
              v-model:open="open"
              :language="language"
              :active="active"
              :message="message"
            />
            <UiField
              :label="t('bookingPages.fields.country')"
              :hint="t('bookingPages.fields.countryHint')"
              :errors="message('defaultCountry')"
            >
              <UiNativeSelect
                v-model="draft.defaultCountry"
                :options="countries"
                :placeholder="t('bookingPages.fields.noCountry')"
                data-testid="booking-page-country"
              />
            </UiField>
            <p
              v-if="page.remoteOnly"
              class="text-sm text-on-surface-muted"
              data-testid="booking-remote-answers"
            >
              {{ t('bookingPages.storage.answers') }}
            </p>
            <UiCheckbox
              v-else-if="page.kind !== 'event'"
              v-model="draft.detailsInEvent"
              :label="t('bookingPages.fields.inEvent')"
              :description="t('bookingPages.fields.inEventHint')"
              data-testid="booking-page-details"
            />
          </div>
        </SettingsCard>
        <div class="flex flex-col gap-3">
          <FormAlert :message="formError" />
          <div class="flex justify-end gap-2">
            <UiButton variant="ghost" :disabled="!dirty || pending" @click="reset()">
              {{ t('common.discard') }}
            </UiButton>
            <UiButton
              type="submit"
              :disabled="!dirty"
              :loading="pending"
              data-testid="booking-form-save"
            >
              {{ t('common.save') }}
            </UiButton>
          </div>
        </div>
      </form>
      <SettingsCard
        :title="t('bookingPages.preview.title')"
        :description="t('bookingPages.preview.hint')"
        class="min-w-0 xl:sticky xl:top-20 xl:max-h-[calc(100dvh-6rem)] xl:overflow-y-auto"
        :class="{ 'hidden xl:block': pane !== 'preview' }"
      >
        <FormPreview :files="page.files" :form="draft" :locale="active" :language="language" />
      </SettingsCard>
    </div>
  </div>
</template>
