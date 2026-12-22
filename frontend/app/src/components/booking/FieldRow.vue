<script setup lang="ts">
import { computed, inject, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  ArrowDown,
  ArrowUp,
  ChevronRight,
  CircleAlert,
  EllipsisVertical,
  Eye,
  EyeOff,
  GripVertical,
  Split,
  Trash2,
} from '@lucide/vue'
import {
  UiButton,
  UiCheckbox,
  UiField,
  UiInput,
  UiMenu,
  UiMenuItem,
  UiMenuSeparator,
  UiNativeSelect,
} from '@scalendarplus/ui'
import type { Locale } from '@/i18n'
import {
  canTakeFiles,
  conditionError,
  conditionSources,
  fieldTypes,
  flowDepth,
  hasLength,
  newOption,
  usedOptions,
  type FieldDraft,
  type FieldType,
} from '@/lib/bookingForm'
import { mainText } from '@/lib/bookingTexts'
import ConditionEditor from './ConditionEditor.vue'
import OptionsEditor from './OptionsEditor.vue'
import { fieldIcons } from './fieldIcons'

/** A field of the form builder: one line with what matters, unfolded with all its settings. */
const props = defineProps<{
  fields: readonly FieldDraft[]
  index: number
  language: Locale
  /** The language the texts are written in. */
  active: Locale
  nameOf: (field: FieldDraft) => string
  message: (path: string) => string | null
  canAdd: boolean
  dragged: boolean
}>()
const emit = defineEmits<{
  grab: [event: PointerEvent]
  move: [offset: number]
  remove: []
  addField: [option: number, type: FieldType]
  openField: [field: number]
}>()
const field = defineModel<FieldDraft>({ required: true })
const open = defineModel<boolean>('open', { required: true })
const { t, locale } = useI18n()

const id = useId()
const testid = computed(() => `booking-field-${props.index}`)
const name = computed(() => props.nameOf(field.value))
const change = (patch: Partial<FieldDraft>) => (field.value = { ...field.value, ...patch })
const write = (member: 'label' | 'help' | 'patternMessage', text: string) =>
  change({ [member]: { ...field.value[member], [props.active]: text } })
const error = (member: string) => props.message(`fields.${field.value.id}.${member}`)
/** Only the main language is required, so its message would confuse at a translation. */
const labelError = computed(() => (props.active === props.language ? error('label') : null))
const placeholder = (member: 'label' | 'help' | 'patternMessage') =>
  props.active === props.language ? '' : mainText(field.value[member], props.language)

const files = inject(canTakeFiles, null)
const types = computed(() =>
  fieldTypes
    .filter((type) => type !== 'file' || files?.value || field.value.type === 'file')
    .map((value) => ({ value, label: t(`bookingPages.fields.types.${value}`) })),
)
function changeType(type: FieldType) {
  const options =
    type === 'select' && field.value.options.length === 0
      ? [newOption(), newOption()]
      : field.value.options
  change({ type, options })
}

const sources = computed(() => conditionSources(props.fields, props.index))
/** Shown at once, not only after saving: moving a field can break its condition. */
const flowError = computed(() => {
  const found = conditionError(props.fields, props.index, props.language)
  // No option picked yet is a normal state while editing.
  if (!found || (found.key === 'conditionOptions' && !error('showIf'))) return null
  return t(`bookingPages.errors.${found.key}`)
})
const condition = computed(() => {
  const { showIf } = field.value
  const source = showIf && props.fields.find((f) => f.id === showIf.field)
  if (!source) return null
  const options = usedOptions(source, props.language)
    .filter((o) => showIf.options.includes(o.id))
    .map((o) => mainText(o.label, props.language))
  return t('bookingPages.fields.onlyIf', {
    name: props.nameOf(source),
    options: options.length
      ? new Intl.ListFormat(locale.value, { type: 'disjunction' }).format(options)
      : '…',
  })
})
const dependents = computed(() => props.fields.filter((f) => f.showIf?.field === field.value.id))
/** Guests don't get fields that depend on a hidden one. */
const unreachable = computed(() => {
  const above = (f: FieldDraft): boolean => {
    const source = f.showIf && props.fields.find((s) => s.id === f.showIf!.field)
    return (
      !!source &&
      source.id !== f.id &&
      (source.hidden || (props.fields.indexOf(source) < props.fields.indexOf(f) && above(source)))
    )
  }
  return !field.value.hidden && above(field.value)
})
const wrong = computed(
  () =>
    !!flowError.value ||
    ['label', 'options', 'showIf', 'minLength', 'maxLength', 'pattern', 'min', 'max', 'type'].some(
      (m) => error(m),
    ),
)
const indent = computed(() => Math.min(flowDepth(props.fields, field.value), 3))
</script>

<template>
  <li
    :data-field="field.id"
    :data-testid="testid"
    class="rounded-xl border bg-surface-raised"
    :class="[
      wrong ? 'border-danger' : 'border-border',
      dragged ? 'relative z-10 opacity-90 shadow-overlay' : '',
      ['', 'ml-4 sm:ml-6', 'ml-8 sm:ml-12', 'ml-12 sm:ml-18'][indent],
    ]"
  >
    <div class="flex items-center gap-0.5 p-1">
      <button
        type="button"
        class="flex h-11 w-8 shrink-0 cursor-grab touch-none items-center justify-center rounded-lg text-on-surface-muted select-none hover:bg-surface-hover focus-visible:outline-2 focus-visible:outline-focus active:cursor-grabbing"
        :aria-label="t('bookingPages.fields.drag', { name })"
        aria-describedby="booking-fields-drag-hint"
        :data-testid="`${testid}-drag`"
        @pointerdown="emit('grab', $event)"
        @keydown.up.prevent="emit('move', -1)"
        @keydown.down.prevent="emit('move', 1)"
        @contextmenu.prevent
      >
        <GripVertical class="size-4" aria-hidden="true" />
      </button>
      <button
        type="button"
        class="flex min-h-11 min-w-0 flex-1 items-center gap-2.5 rounded-lg px-1.5 py-1 text-left hover:bg-surface-hover focus-visible:outline-2 focus-visible:outline-focus"
        :aria-expanded="open"
        :aria-controls="open ? `${id}-body` : undefined"
        :data-testid="`${testid}-toggle`"
        @click="open = !open"
      >
        <ChevronRight
          class="size-4 shrink-0 text-on-surface-muted transition-transform"
          :class="{ 'rotate-90': open }"
          aria-hidden="true"
        />
        <component
          :is="fieldIcons[field.type]"
          class="size-4 shrink-0 text-on-surface-muted max-sm:hidden"
          aria-hidden="true"
        />
        <span class="flex min-w-0 flex-col">
          <span
            class="truncate text-sm font-medium"
            :class="{ 'text-on-surface-muted': field.hidden || unreachable }"
          >
            {{ name }}<span v-if="field.required" aria-hidden="true"> *</span>
          </span>
          <span class="truncate text-xs text-on-surface-muted">
            {{ t(`bookingPages.fields.types.${field.type}`) }}
            <template v-if="field.required">
              <span class="sr-only">· {{ t('bookingPages.fields.required') }}</span>
            </template>
            <template v-if="field.hidden"> · {{ t('bookingPages.fields.hidden') }}</template>
            <template v-else-if="unreachable">
              · {{ t('bookingPages.fields.unreachable') }}</template
            >
          </span>
          <span
            v-if="condition"
            class="flex min-w-0 items-center gap-1 text-xs text-on-surface-muted"
            :data-testid="`${testid}-condition`"
          >
            <Split class="size-3 shrink-0" aria-hidden="true" />
            <span class="truncate">{{ condition }}</span>
          </span>
        </span>
        <CircleAlert
          v-if="wrong"
          class="ml-auto size-4 shrink-0 text-on-danger-soft"
          role="img"
          :aria-label="t('bookingPages.fields.wrong')"
        />
      </button>
      <UiButton
        variant="ghost"
        size="icon"
        :aria-label="
          t(field.hidden ? 'bookingPages.fields.show' : 'bookingPages.fields.hide', { name })
        "
        :title="t(field.hidden ? 'bookingPages.fields.showShort' : 'bookingPages.fields.hideShort')"
        :data-testid="`${testid}-hide`"
        @click="change({ hidden: !field.hidden })"
      >
        <component :is="field.hidden ? EyeOff : Eye" class="size-4" aria-hidden="true" />
      </UiButton>
      <UiMenu :testid="`${testid}-menu`">
        <template #trigger>
          <UiButton
            variant="ghost"
            size="icon"
            :aria-label="t('bookingPages.fields.more', { name })"
            :data-testid="`${testid}-more`"
          >
            <EllipsisVertical class="size-4" aria-hidden="true" />
          </UiButton>
        </template>
        <UiMenuItem
          :disabled="index === 0"
          :data-testid="`${testid}-up`"
          @select="emit('move', -1)"
        >
          <ArrowUp aria-hidden="true" />{{ t('bookingPages.fields.upShort') }}
        </UiMenuItem>
        <UiMenuItem
          :disabled="index === fields.length - 1"
          :data-testid="`${testid}-down`"
          @select="emit('move', 1)"
        >
          <ArrowDown aria-hidden="true" />{{ t('bookingPages.fields.downShort') }}
        </UiMenuItem>
        <UiMenuSeparator />
        <UiMenuItem danger :data-testid="`${testid}-remove`" @select="emit('remove')">
          <Trash2 aria-hidden="true" />{{ t('bookingPages.fields.removeShort') }}
        </UiMenuItem>
      </UiMenu>
    </div>

    <div v-if="open" :id="`${id}-body`" class="flex flex-col gap-4 border-t border-border p-4">
      <div class="grid gap-4 sm:grid-cols-[minmax(0,1fr)_12rem]">
        <UiField :label="t('bookingPages.fields.label')" :errors="labelError" required>
          <UiInput
            :model-value="field.label[active]"
            :placeholder="placeholder('label')"
            :lang="active"
            maxlength="300"
            autocomplete="off"
            :data-testid="`${testid}-label`"
            @update:model-value="write('label', $event ?? '')"
          />
        </UiField>
        <UiField :label="t('bookingPages.fields.type')" :errors="error('type')">
          <UiNativeSelect
            :model-value="field.type"
            :options="types"
            :data-testid="`${testid}-type`"
            @update:model-value="changeType($event as FieldType)"
          />
        </UiField>
      </div>
      <UiField :label="t('bookingPages.fields.help')" :errors="error('help')">
        <UiInput
          :model-value="field.help[active]"
          :placeholder="placeholder('help')"
          :lang="active"
          maxlength="500"
          autocomplete="off"
          :data-testid="`${testid}-help`"
          @update:model-value="write('help', $event ?? '')"
        />
      </UiField>
      <OptionsEditor
        v-if="field.type === 'select'"
        :model-value="field.options"
        :label="t('bookingPages.fields.options')"
        :language="language"
        :active="active"
        :error="error('options')"
        :dependents="dependents"
        :name-of="nameOf"
        :can-add="canAdd"
        :testid="`${testid}-option`"
        @update:model-value="change({ options: $event })"
        @add-field="(option, type) => emit('addField', option, type)"
        @open="emit('openField', $event)"
      />
      <div v-if="hasLength(field.type) || field.type === 'number'" class="grid grid-cols-2 gap-4">
        <UiField
          v-for="member in hasLength(field.type)
            ? (['minLength', 'maxLength'] as const)
            : (['min', 'max'] as const)"
          :key="member"
          :label="t(`bookingPages.fields.${member}`)"
          :errors="error(member)"
        >
          <UiInput
            :model-value="field[member]"
            inputmode="decimal"
            autocomplete="off"
            :data-testid="`${testid}-${member}`"
            @update:model-value="change({ [member]: $event })"
          />
        </UiField>
      </div>
      <p v-if="field.type === 'file'" class="text-sm text-on-surface-muted">
        {{ t(files ? 'bookingPages.fields.fileHint' : 'bookingPages.fields.fileOff') }}
      </p>
      <div v-if="field.type === 'text'" class="grid gap-4 sm:grid-cols-2">
        <UiField
          :label="t('bookingPages.fields.pattern')"
          :hint="t('bookingPages.fields.patternHint')"
          :errors="error('pattern')"
        >
          <UiInput
            :model-value="field.pattern"
            class="font-mono"
            maxlength="200"
            autocomplete="off"
            spellcheck="false"
            :data-testid="`${testid}-pattern`"
            @update:model-value="change({ pattern: $event ?? '' })"
          />
        </UiField>
        <UiField
          v-if="field.pattern.trim()"
          :label="t('bookingPages.fields.patternMessage')"
          :errors="error('patternMessage')"
        >
          <UiInput
            :model-value="field.patternMessage[active]"
            :placeholder="placeholder('patternMessage') || t('booking.errors.pattern')"
            :lang="active"
            maxlength="200"
            autocomplete="off"
            :data-testid="`${testid}-patternMessage`"
            @update:model-value="write('patternMessage', $event ?? '')"
          />
        </UiField>
      </div>
      <UiCheckbox
        :model-value="field.required"
        :label="
          t(
            field.type === 'checkbox'
              ? 'bookingPages.fields.mustTick'
              : 'bookingPages.fields.required',
          )
        "
        :data-testid="`${testid}-required`"
        @update:model-value="change({ required: $event === true })"
      />
      <ConditionEditor
        :model-value="field.showIf"
        :sources="sources"
        :language="language"
        :name-of="nameOf"
        :error="flowError ?? error('showIf')"
        :testid="`${testid}-when`"
        @update:model-value="change({ showIf: $event })"
      />
    </div>
  </li>
</template>
