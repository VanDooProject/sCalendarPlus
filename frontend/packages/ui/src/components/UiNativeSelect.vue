<script setup lang="ts">
import { useFieldControl } from '../composables/field'
import type { UiSelectOption } from '../types'

/**
 * The browser's own select: for long lists, browser autofill (`autocomplete="country"`) and pages in
 * an iframe, where the popup of {@link UiSelect} would be cut off.
 */
const props = defineProps<{
  options: readonly UiSelectOption[]
  /** Shown while nothing is chosen (value `''`). */
  placeholder?: string
  id?: string
  invalid?: boolean
}>()
const model = defineModel<string>({ default: '' })
const { id, describedBy, invalid, required } = useFieldControl(props)
</script>

<template>
  <select
    :id="id"
    v-model="model"
    :aria-describedby="describedBy"
    :aria-invalid="invalid || undefined"
    :required="required || undefined"
    class="h-10 w-full rounded-lg border bg-surface-raised px-3 text-base text-on-surface shadow-xs transition-colors focus-visible:outline-2 focus-visible:-outline-offset-1 focus-visible:outline-focus disabled:opacity-55 sm:text-sm"
    :class="invalid ? 'border-danger' : 'border-border-strong hover:border-on-surface-muted'"
  >
    <option v-if="placeholder !== undefined" value="">{{ placeholder }}</option>
    <option v-for="option in options" :key="option.value" :value="option.value">
      {{ option.label }}
    </option>
  </select>
</template>
