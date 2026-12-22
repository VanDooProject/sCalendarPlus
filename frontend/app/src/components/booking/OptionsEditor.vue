<script setup lang="ts">
import { nextTick, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ArrowUp, CornerDownRight, Plus, X } from '@lucide/vue'
import { UiButton, UiInput } from '@scalenderplus/ui'
import type { Locale } from '@/i18n'
import {
  maxOptions,
  newOption,
  type FieldDraft,
  type FieldType,
  type OptionDraft,
} from '@/lib/bookingForm'
import { emptyTexts, mainText } from '@/lib/bookingTexts'
import AddFieldMenu from './AddFieldMenu.vue'

/** The choices of a select, each with the fields that are asked after it. */
const props = defineProps<{
  label: string
  language: Locale
  /** The language the labels are written in. */
  active: Locale
  error: string | null
  /** Fields that depend on an option of this select. */
  dependents: readonly FieldDraft[]
  nameOf: (field: FieldDraft) => string
  canAdd: boolean
  testid: string
}>()
const emit = defineEmits<{ addField: [option: number, type: FieldType]; open: [field: number] }>()
const model = defineModel<OptionDraft[]>({ required: true })
const { t } = useI18n()

const list = ref<HTMLElement>()
async function focus(index: number) {
  await nextTick()
  list.value?.querySelectorAll('input')[index]?.focus()
}
const write = (option: OptionDraft, text: string) =>
  (model.value = model.value.map((o) =>
    o.id === option.id ? { ...o, label: { ...o.label, [props.active]: text } } : o,
  ))
function insert(index: number, texts: string[]) {
  const added = texts.map((text) => newOption({ ...emptyTexts(), [props.active]: text }))
  model.value = [...model.value.slice(0, index), ...added, ...model.value.slice(index)].slice(
    0,
    maxOptions,
  )
  void focus(index + added.length - 1)
}
function up(index: number) {
  const options = [...model.value]
  options.splice(index - 1, 0, ...options.splice(index, 1))
  model.value = options
}
/** Several lines become several options. */
function paste(event: ClipboardEvent, index: number) {
  const lines = (event.clipboardData?.getData('text') ?? '')
    .split(/\r?\n/)
    .map((line) => line.trim().slice(0, 200))
    .filter(Boolean)
  if (lines.length < 2) return
  event.preventDefault()
  const option = model.value[index]!
  if (option.label[props.active].trim()) return insert(index + 1, lines)
  write(option, lines[0]!)
  insert(index + 1, lines.slice(1))
}
const after = (option: OptionDraft) =>
  props.dependents.filter((f) => f.showIf?.options.includes(option.id))
const optionName = (option: OptionDraft, index: number) =>
  mainText(option.label, props.language) ||
  t('bookingPages.fields.optionNumber', { number: index + 1 })
</script>

<template>
  <fieldset class="flex min-w-0 flex-col gap-3">
    <legend class="mb-1 text-sm font-medium">{{ label }}</legend>
    <p class="text-sm text-on-surface-muted">{{ t('bookingPages.fields.optionsHint') }}</p>
    <ol ref="list" class="flex flex-col gap-3">
      <li v-for="(option, i) in model" :key="option.id" class="flex flex-col gap-1">
        <div class="flex items-center gap-1">
          <div class="min-w-0 flex-1">
            <UiInput
              :model-value="option.label[active]"
              :placeholder="active === language ? '' : mainText(option.label, language)"
              :aria-label="t('bookingPages.fields.optionNumber', { number: i + 1 })"
              :invalid="!!error"
              maxlength="200"
              autocomplete="off"
              :lang="active"
              :data-testid="`${testid}-${i}`"
              @update:model-value="write(option, $event ?? '')"
              @keydown.enter.prevent="insert(i + 1, [''])"
              @paste="paste($event, i)"
            />
          </div>
          <UiButton
            variant="ghost"
            size="icon"
            :disabled="i === 0"
            :aria-label="t('bookingPages.fields.up', { name: optionName(option, i) })"
            @click="up(i)"
          >
            <ArrowUp class="size-4" aria-hidden="true" />
          </UiButton>
          <UiButton
            variant="ghost"
            size="icon"
            :aria-label="t('bookingPages.fields.remove', { name: optionName(option, i) })"
            :data-testid="`${testid}-${i}-remove`"
            @click="model = model.filter((o) => o.id !== option.id)"
          >
            <X class="size-4" aria-hidden="true" />
          </UiButton>
        </div>
        <div
          v-if="mainText(option.label, language)"
          class="flex flex-wrap items-center gap-1 pl-3 text-sm text-on-surface-muted"
        >
          <CornerDownRight class="size-4 shrink-0" aria-hidden="true" />
          <template v-if="after(option).length">
            <span class="sr-only">{{ t('bookingPages.fields.thenAsks') }}</span>
            <button
              v-for="field in after(option)"
              :key="field.id"
              type="button"
              class="max-w-full truncate rounded-md bg-surface-hover px-2 py-1 font-medium text-on-surface hover:underline focus-visible:outline-2 focus-visible:outline-focus"
              @click="emit('open', field.id)"
            >
              {{ nameOf(field) }}
            </button>
          </template>
          <AddFieldMenu
            v-if="canAdd"
            small
            :label="t('bookingPages.fields.addForOption')"
            :aria-label="t('bookingPages.fields.addForOptionName', { name: optionName(option, i) })"
            :testid="`${testid}-${i}-add`"
            @add="emit('addField', option.id, $event)"
          />
        </div>
      </li>
    </ol>
    <p v-if="error" class="text-sm text-on-danger-soft" data-testid="field-error">{{ error }}</p>
    <UiButton
      v-if="model.length < maxOptions"
      variant="secondary"
      size="sm"
      class="self-start"
      :data-testid="`${testid}-add`"
      @click="insert(model.length, [''])"
    >
      <Plus class="size-4" aria-hidden="true" />{{ t('bookingPages.fields.addOption') }}
    </UiButton>
  </fieldset>
</template>
