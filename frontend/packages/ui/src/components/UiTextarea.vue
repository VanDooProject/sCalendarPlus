<script setup lang="ts">
import { useFieldControl } from '../composables/field'

const props = defineProps<{ id?: string; invalid?: boolean }>()
const model = defineModel<string>({ default: '' })
const { id, describedBy, invalid, required } = useFieldControl(props)
</script>

<template>
  <textarea
    :id="id"
    v-model="model"
    :aria-describedby="describedBy"
    :aria-invalid="invalid || undefined"
    :required="required || undefined"
    class="min-h-20 w-full rounded-lg border bg-surface-raised px-3 py-2 text-base text-on-surface shadow-xs transition-colors placeholder:text-on-surface-muted focus:outline-2 focus:-outline-offset-1 focus:outline-focus disabled:opacity-55 sm:text-sm"
    :class="invalid ? 'border-danger' : 'border-border-strong hover:border-on-surface-muted'"
  />
</template>
