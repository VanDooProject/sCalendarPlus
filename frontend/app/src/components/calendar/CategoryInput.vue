<script setup lang="ts">
import { computed, ref, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import { X } from '@lucide/vue'
import { UiInput } from '@scalendarplus/ui'
import { useEventCategories } from '@/composables/eventFilter'

/**
 * Categories as removable chips and an input that adds one with Enter, a comma or on leaving it
 * (so a typed name is not lost on save). Known categories are suggested.
 */
const model = defineModel<string[]>({ required: true })

const { t } = useI18n()
const listId = useId()
const text = ref('')
const input = ref<InstanceType<typeof UiInput>>()

const known = useEventCategories()
const has = (name: string) => model.value.some((c) => c.toLowerCase() === name.toLowerCase())
const suggestions = computed(() => (known.data.value ?? []).filter((c) => !has(c)))

function add() {
  const names = text.value
    .split(',')
    .map((c) => c.trim())
    .filter(Boolean)
  text.value = ''
  for (const name of names) {
    // Keep one spelling per category: the known one when it only differs in case.
    const spelling = suggestions.value.find((c) => c.toLowerCase() === name.toLowerCase()) ?? name
    if (!has(spelling)) model.value = [...model.value, spelling]
  }
}

function onKey(event: KeyboardEvent) {
  if (event.isComposing) return
  if (event.key === ',' || (event.key === 'Enter' && text.value.trim())) {
    event.preventDefault()
    add()
  } else if (event.key === 'Backspace' && text.value === '' && model.value.length > 0) {
    model.value = model.value.slice(0, -1)
  }
}

function remove(name: string) {
  model.value = model.value.filter((c) => c !== name)
  input.value?.focus()
}
</script>

<template>
  <div class="flex flex-col gap-2">
    <ul v-if="model.length" class="flex flex-wrap gap-1.5" data-testid="event-categories">
      <li
        v-for="name in model"
        :key="name"
        class="inline-flex items-center gap-1 rounded-md bg-surface-hover py-0.5 pr-0.5 pl-2 text-sm"
      >
        {{ name }}
        <button
          type="button"
          class="inline-flex size-6 items-center justify-center rounded text-on-surface-muted hover:text-on-surface focus-visible:outline-2 focus-visible:outline-focus"
          :aria-label="t('categories.remove', { name })"
          @click="remove(name)"
        >
          <X class="size-3.5" aria-hidden="true" />
        </button>
      </li>
    </ul>
    <UiInput
      ref="input"
      v-model="text"
      maxlength="50"
      autocomplete="off"
      :list="listId"
      :placeholder="t('categories.add')"
      data-testid="event-category-input"
      @keydown="onKey"
      @blur="add"
    />
    <datalist :id="listId">
      <option v-for="name in suggestions" :key="name" :value="name" />
    </datalist>
  </div>
</template>
