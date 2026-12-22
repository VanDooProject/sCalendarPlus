<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { UiCheckbox, UiField, UiNativeSelect } from '@scalendarplus/ui'
import type { Locale } from '@/i18n'
import { usedOptions, type ConditionDraft, type FieldDraft } from '@/lib/bookingForm'
import { mainText } from '@/lib/bookingTexts'

/** When a field is asked: always, or after certain answers to a select further up. */
const props = defineProps<{
  sources: readonly FieldDraft[]
  language: Locale
  nameOf: (field: FieldDraft) => string
  error: string | null
  testid: string
}>()
const model = defineModel<ConditionDraft | null>({ required: true })
const { t } = useI18n()

const always = 'always'
const choices = computed(() => [
  { value: always, label: t('bookingPages.fields.always') },
  ...props.sources.map((f) => ({
    value: String(f.id),
    label: t('bookingPages.fields.dependsOn', { name: props.nameOf(f) }),
  })),
])
const source = computed(() => props.sources.find((f) => f.id === model.value?.field))
const selected = computed({
  get: () => (model.value ? (source.value ? String(source.value.id) : '') : always),
  set: (value) => (model.value = value === always ? null : { field: Number(value), options: [] }),
})
function toggle(option: number, on: boolean) {
  if (!model.value) return
  const rest = model.value.options.filter((id) => id !== option)
  model.value = { ...model.value, options: on ? [...rest, option] : rest }
}
</script>

<template>
  <div v-if="sources.length || model" class="flex flex-col gap-3">
    <UiField :label="t('bookingPages.fields.when')" :errors="error">
      <UiNativeSelect
        v-model="selected"
        :options="choices"
        :placeholder="model && !source ? t('booking.choose') : undefined"
        :data-testid="testid"
      />
    </UiField>
    <div
      v-if="source"
      role="group"
      :aria-label="t('bookingPages.fields.whenOptions', { name: nameOf(source) })"
      class="flex flex-col gap-2 pl-1"
    >
      <UiCheckbox
        v-for="(option, i) in usedOptions(source, language)"
        :key="option.id"
        :model-value="model?.options.includes(option.id) ?? false"
        :label="mainText(option.label, language)"
        :data-testid="`${testid}-${i}`"
        @update:model-value="toggle(option.id, $event === true)"
      />
    </div>
  </div>
</template>
