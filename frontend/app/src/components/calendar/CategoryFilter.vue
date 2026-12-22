<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useEventCategories, useEventFilter } from '@/composables/eventFilter'

/** The category filter in the sidebar; hidden while there is no category to choose. */
const { t } = useI18n()
const known = useEventCategories()
const { categories, setCategories } = useEventFilter()

const same = (a: string, b: string) => a.toLowerCase() === b.toLowerCase()
const isOn = (name: string) => categories.value.some((c) => same(c, name))

/** Known categories, plus chosen ones that no event has any more (so they can be turned off). */
const options = computed(() => {
  const names = known.data.value ?? []
  return [...names, ...categories.value.filter((c) => !names.some((n) => same(n, c)))]
})

function toggle(name: string) {
  setCategories(
    isOn(name) ? categories.value.filter((c) => !same(c, name)) : [...categories.value, name],
  )
}
</script>

<template>
  <section v-if="options.length" aria-labelledby="sidebar-categories">
    <div class="flex items-center justify-between pr-1 pb-2 pl-3">
      <h2
        id="sidebar-categories"
        class="text-xs font-semibold tracking-wider text-on-surface-muted uppercase"
      >
        {{ t('sidebar.categories') }}
      </h2>
      <button
        v-if="categories.length"
        type="button"
        class="rounded-md px-2 text-xs font-medium text-primary hover:underline focus-visible:outline-2 focus-visible:outline-focus"
        data-testid="category-filter-clear"
        @click="setCategories([])"
      >
        {{ t('categories.clear') }}
      </button>
    </div>
    <ul class="flex flex-wrap gap-1.5 px-3" data-testid="category-filter">
      <li v-for="name in options" :key="name" class="max-w-full">
        <button
          type="button"
          class="max-w-full truncate rounded-full border px-2.5 py-1 text-xs font-medium transition-colors focus-visible:outline-2 focus-visible:outline-focus"
          :class="
            isOn(name)
              ? 'border-primary bg-primary-soft text-on-primary-soft'
              : 'border-border-strong text-on-surface hover:bg-surface-hover'
          "
          :aria-pressed="isOn(name)"
          @click="toggle(name)"
        >
          {{ name }}
        </button>
      </li>
    </ul>
  </section>
</template>
