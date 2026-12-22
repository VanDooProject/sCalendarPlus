<script setup lang="ts">
import {
  DropdownMenuContent,
  DropdownMenuPortal,
  DropdownMenuRoot,
  DropdownMenuTrigger,
} from 'reka-ui'

/** Dropdown menu: the `trigger` slot is the button (rendered as child), the default slot the items. */
withDefaults(
  defineProps<{
    align?: 'start' | 'center' | 'end'
    testid?: string
  }>(),
  { align: 'end' },
)
const open = defineModel<boolean>('open', { default: false })
/** Closing returns the focus to the trigger; `preventDefault()` keeps it where an item moved it. */
defineEmits<{ closeAutoFocus: [event: Event] }>()
</script>

<template>
  <DropdownMenuRoot v-model:open="open" :modal="false">
    <DropdownMenuTrigger as-child>
      <slot name="trigger" />
    </DropdownMenuTrigger>
    <DropdownMenuPortal>
      <DropdownMenuContent
        :align="align"
        :side-offset="6"
        :collision-padding="8"
        :data-testid="testid"
        class="z-50 max-h-(--reka-dropdown-menu-content-available-height) min-w-56 animate-scale-in overflow-y-auto rounded-xl border border-border bg-surface-raised p-1 text-on-surface shadow-overlay"
        @close-auto-focus="$emit('closeAutoFocus', $event)"
      >
        <slot />
      </DropdownMenuContent>
    </DropdownMenuPortal>
  </DropdownMenuRoot>
</template>
