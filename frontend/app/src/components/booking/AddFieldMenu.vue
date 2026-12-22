<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { Plus } from '@lucide/vue'
import { UiButton, UiMenu, UiMenuItem } from '@scalenderplus/ui'
import { fieldTypes, type FieldType } from '@/lib/bookingForm'
import { fieldIcons } from './fieldIcons'

/** Button that asks for the type of the new field. */
defineProps<{ label: string; ariaLabel?: string; small?: boolean; testid: string }>()
const emit = defineEmits<{ add: [type: FieldType] }>()
const { t } = useI18n()
</script>

<template>
  <UiMenu align="start" :testid="`${testid}-menu`">
    <template #trigger>
      <UiButton
        :variant="small ? 'ghost' : 'secondary'"
        :size="small ? 'sm' : 'md'"
        :aria-label="ariaLabel"
        :data-testid="testid"
      >
        <Plus class="size-4" aria-hidden="true" />{{ label }}
      </UiButton>
    </template>
    <UiMenuItem
      v-for="type in fieldTypes"
      :key="type"
      :data-testid="`${testid}-${type}`"
      @select="emit('add', type)"
    >
      <component :is="fieldIcons[type]" aria-hidden="true" />
      {{ t(`bookingPages.fields.types.${type}`) }}
    </UiMenuItem>
  </UiMenu>
</template>
