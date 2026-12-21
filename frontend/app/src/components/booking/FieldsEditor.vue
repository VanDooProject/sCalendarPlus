<script setup lang="ts">
import { computed, nextTick, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ArrowDown, ArrowUp, Plus, Trash2 } from '@lucide/vue'
import {
  UiButton,
  UiCheckbox,
  UiField,
  UiInput,
  UiNativeSelect,
  UiTextarea,
} from '@scalenderplus/ui'
import { fieldTypes, hasLength, newField, type FieldDraft, type FieldType } from '@/lib/bookingPage'

/** The form builder: fields in order with type, label and the checks of the type. */
const props = defineProps<{ message: (path: string) => string | null }>()
const model = defineModel<FieldDraft[]>({ required: true })
const { t } = useI18n()

const maxFields = 40
const types = computed(() =>
  fieldTypes.map((value) => ({ value, label: t(`bookingPages.fields.types.${value}`) })),
)

const adding = ref<FieldType>('text')
const list = ref<HTMLElement>()

async function add() {
  const field = newField(adding.value)
  // Types that ask for exactly one thing get their name as label; it can be changed.
  if (['email', 'phone', 'address', 'billing_address'].includes(field.type))
    field.label = t(`bookingPages.fields.types.${field.type}`)
  model.value = [...model.value, field]
  await nextTick()
  list.value?.querySelector<HTMLElement>(`[data-field="${field.id}"] input`)?.focus()
}
const change = (id: number, patch: Partial<FieldDraft>) =>
  (model.value = model.value.map((f) => (f.id === id ? { ...f, ...patch } : f)))
const remove = (id: number) => (model.value = model.value.filter((f) => f.id !== id))
function move(index: number, offset: number) {
  const next = [...model.value]
  const [field] = next.splice(index, 1)
  next.splice(index + offset, 0, field!)
  model.value = next
}
const error = (field: FieldDraft, member: string) => props.message(`fields.${field.id}.${member}`)
const name = (field: FieldDraft) => field.label || t(`bookingPages.fields.types.${field.type}`)
</script>

<template>
  <div class="flex flex-col gap-4">
    <p class="text-sm text-on-surface-muted">{{ t('bookingPages.fields.nameAlways') }}</p>
    <ol ref="list" class="flex flex-col gap-3" data-testid="booking-fields">
      <li
        v-for="(field, i) in model"
        :key="field.id"
        :data-field="field.id"
        :data-testid="`booking-field-${i}`"
        class="flex flex-col gap-4 rounded-xl border border-border p-4"
      >
        <div class="grid gap-4 sm:grid-cols-[minmax(0,1fr)_13rem]">
          <UiField :label="t('bookingPages.fields.label')" :errors="error(field, 'label')" required>
            <UiInput
              :model-value="field.label"
              maxlength="300"
              autocomplete="off"
              :data-testid="`booking-field-${i}-label`"
              @update:model-value="change(field.id, { label: $event })"
            />
          </UiField>
          <UiField :label="t('bookingPages.fields.type')">
            <UiNativeSelect
              :model-value="field.type"
              :options="types"
              :data-testid="`booking-field-${i}-type`"
              @update:model-value="change(field.id, { type: $event as FieldType })"
            />
          </UiField>
        </div>
        <UiField :label="t('bookingPages.fields.help')">
          <UiInput
            :model-value="field.help"
            maxlength="500"
            autocomplete="off"
            :data-testid="`booking-field-${i}-help`"
            @update:model-value="change(field.id, { help: $event })"
          />
        </UiField>
        <UiField
          v-if="field.type === 'select'"
          :label="t('bookingPages.fields.options')"
          :hint="t('bookingPages.fields.optionsHint')"
          :errors="error(field, 'options')"
          required
        >
          <UiTextarea
            :model-value="field.options"
            rows="3"
            :data-testid="`booking-field-${i}-options`"
            @update:model-value="change(field.id, { options: $event })"
          />
        </UiField>
        <div v-if="hasLength(field.type) || field.type === 'number'" class="grid grid-cols-2 gap-4">
          <UiField
            v-for="member in hasLength(field.type)
              ? (['minLength', 'maxLength'] as const)
              : (['min', 'max'] as const)"
            :key="member"
            :label="t(`bookingPages.fields.${member}`)"
            :errors="error(field, member)"
          >
            <UiInput
              :model-value="field[member]"
              inputmode="decimal"
              autocomplete="off"
              :data-testid="`booking-field-${i}-${member}`"
              @update:model-value="change(field.id, { [member]: $event })"
            />
          </UiField>
        </div>
        <div class="flex flex-wrap items-center justify-between gap-2">
          <UiCheckbox
            :model-value="field.required"
            :label="
              t(
                field.type === 'checkbox'
                  ? 'bookingPages.fields.mustTick'
                  : 'bookingPages.fields.required',
              )
            "
            :data-testid="`booking-field-${i}-required`"
            @update:model-value="change(field.id, { required: $event === true })"
          />
          <div class="flex gap-1">
            <UiButton
              variant="ghost"
              size="icon"
              :disabled="i === 0"
              :aria-label="t('bookingPages.fields.up', { name: name(field) })"
              :data-testid="`booking-field-${i}-up`"
              @click="move(i, -1)"
            >
              <ArrowUp class="size-4" aria-hidden="true" />
            </UiButton>
            <UiButton
              variant="ghost"
              size="icon"
              :disabled="i === model.length - 1"
              :aria-label="t('bookingPages.fields.down', { name: name(field) })"
              @click="move(i, 1)"
            >
              <ArrowDown class="size-4" aria-hidden="true" />
            </UiButton>
            <UiButton
              variant="ghost"
              size="icon"
              :aria-label="t('bookingPages.fields.remove', { name: name(field) })"
              :data-testid="`booking-field-${i}-remove`"
              @click="remove(field.id)"
            >
              <Trash2 class="size-4" aria-hidden="true" />
            </UiButton>
          </div>
        </div>
      </li>
    </ol>
    <div v-if="model.length < maxFields" class="flex flex-wrap items-end gap-2">
      <UiField :label="t('bookingPages.fields.new')" class="w-56">
        <UiNativeSelect
          :model-value="adding"
          :options="types"
          data-testid="booking-field-new-type"
          @update:model-value="adding = $event as FieldType"
        />
      </UiField>
      <UiButton variant="secondary" data-testid="booking-field-add" @click="add">
        <Plus class="size-4" aria-hidden="true" />{{ t('bookingPages.fields.add') }}
      </UiButton>
    </div>
  </div>
</template>
