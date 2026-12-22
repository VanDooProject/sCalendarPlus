<script setup lang="ts">
import { computed, nextTick, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { UiButton } from '@scalendarplus/ui'
import { useReorder } from '@/composables/reorder'
import type { Locale } from '@/i18n'
import { maxFields, newField, type FieldDraft, type FieldType } from '@/lib/bookingForm'
import { emptyTexts, mainText, makeTexts } from '@/lib/bookingTexts'
import AddFieldMenu from './AddFieldMenu.vue'
import FieldRow from './FieldRow.vue'

/** The fields of the form in order: folded to a line each, moved by a handle, hidden or removed. */
const props = defineProps<{
  language: Locale
  active: Locale
  message: (path: string) => string | null
}>()
const model = defineModel<FieldDraft[]>({ required: true })
/** Ids of the unfolded fields. */
const open = defineModel<number[]>('open', { required: true })
const { t } = useI18n()

const nameOf = (field: FieldDraft) =>
  mainText(field.label, props.language) ||
  t('bookingPages.fields.unnamed', { type: t(`bookingPages.fields.types.${field.type}`) })
const canAdd = computed(() => model.value.length < maxFields)

const list = ref<HTMLElement>()
const inRow = (id: number, selector: string) =>
  list.value?.querySelector<HTMLElement>(`[data-field="${id}"] ${selector}`)
const unfold = (id: number, on = true) =>
  (open.value = on ? [...new Set([...open.value, id])] : open.value.filter((o) => o !== id))
const allOpen = computed(() => model.value.every((f) => open.value.includes(f.id)))

/** Types that ask for exactly one thing get their name as label, in every language. */
const labelOf = (type: FieldType) =>
  ['email', 'phone', 'address', 'billing_address', 'vat_id'].includes(type)
    ? makeTexts((l) => t(`bookingPages.fields.types.${type}`, {}, { locale: l }))
    : emptyTexts()
async function add(type: FieldType, source?: FieldDraft, option?: number) {
  const field = newField(type, labelOf(type))
  let at = model.value.length
  if (source && option !== undefined) {
    field.showIf = { field: source.id, options: [option] }
    // Behind the select and what already follows from it.
    at = model.value.indexOf(source) + 1
    const flow = new Set([source.id])
    while (at < model.value.length && flow.has(model.value[at]!.showIf?.field ?? -1))
      flow.add(model.value[at++]!.id)
  }
  model.value = [...model.value.slice(0, at), field, ...model.value.slice(at)]
  unfold(field.id)
  // The menu gives the focus back to its button first.
  await nextTick()
  setTimeout(() => {
    const input = inRow(field.id, 'input')
    input?.focus()
    input?.scrollIntoView?.({ block: 'center' })
  })
}
async function show(id: number) {
  unfold(id)
  await nextTick()
  const toggle = inRow(id, '[aria-expanded]')
  toggle?.focus()
  toggle?.scrollIntoView?.({ block: 'center' })
}

const announcement = ref('')
function move(from: number, to: number) {
  const field = model.value[from]
  if (!field || to < 0 || to >= model.value.length) return
  const others = model.value.filter((f) => f !== field)
  model.value = [...others.slice(0, to), field, ...others.slice(to)]
  announcement.value = t('bookingPages.fields.moved', {
    name: nameOf(field),
    position: to + 1,
    count: model.value.length,
  })
}
async function step(index: number, offset: number) {
  const id = model.value[index]!.id
  const byHandle = document.activeElement === inRow(id, '[aria-describedby]')
  move(index, index + offset)
  await nextTick()
  // Moving the row in the document takes the focus from its handle.
  if (byHandle) inRow(id, '[aria-describedby]')?.focus()
}
const { drag, line, begin } = useReorder({
  rows: () => [...(list.value?.querySelectorAll<HTMLElement>(':scope > [data-field]') ?? [])],
  move,
})
</script>

<template>
  <div class="flex flex-col gap-3">
    <div class="flex min-h-8 items-center justify-between gap-3">
      <p class="text-sm text-on-surface-muted">{{ t('bookingPages.fields.nameAlways') }}</p>
      <UiButton
        v-if="model.length > 1"
        variant="ghost"
        size="sm"
        data-testid="booking-fields-fold"
        @click="open = allOpen ? [] : model.map((f) => f.id)"
      >
        {{ t(allOpen ? 'bookingPages.fields.foldAll' : 'bookingPages.fields.unfoldAll') }}
      </UiButton>
    </div>
    <p id="booking-fields-drag-hint" class="sr-only">{{ t('bookingPages.fields.dragHint') }}</p>
    <p class="sr-only" aria-live="polite" data-testid="booking-fields-status">
      {{ announcement }}
    </p>
    <ol
      ref="list"
      class="relative flex flex-col gap-2"
      :class="{ 'select-none': drag }"
      data-testid="booking-fields"
    >
      <FieldRow
        v-for="(field, i) in model"
        :key="field.id"
        :model-value="field"
        :open="open.includes(field.id)"
        :fields="model"
        :index="i"
        :language="language"
        :active="active"
        :name-of="nameOf"
        :message="message"
        :can-add="canAdd"
        :dragged="drag?.from === i"
        :class="{
          'before:absolute before:inset-x-0 before:-top-1.5 before:h-1 before:rounded-full before:bg-primary':
            line === i,
          'after:absolute after:inset-x-0 after:-bottom-1.5 after:h-1 after:rounded-full after:bg-primary':
            line === model.length && i === model.length - 1,
          relative: line !== null,
        }"
        :style="drag?.from === i ? { transform: `translateY(${drag.offset}px)` } : undefined"
        @update:model-value="model = model.map((f) => (f.id === $event.id ? $event : f))"
        @update:open="unfold(field.id, $event)"
        @grab="begin($event, i)"
        @move="step(i, $event)"
        @remove="model = model.filter((f) => f.id !== field.id)"
        @add-field="(option, type) => add(type, field, option)"
        @open-field="show"
      />
    </ol>
    <div v-if="canAdd">
      <AddFieldMenu
        :label="t('bookingPages.fields.add')"
        testid="booking-field-add"
        @add="add($event)"
      />
    </div>
  </div>
</template>
