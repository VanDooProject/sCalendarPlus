<script setup lang="ts">
import { computed, inject } from 'vue'
import { useI18n } from 'vue-i18n'
import { Plus } from '@lucide/vue'
import { UiButton, UiMenu, UiMenuItem } from '@scalendarplus/ui'
import { canTakeFiles, fieldTypes, type FieldType } from '@/lib/bookingForm'
import { fieldIcons } from './fieldIcons'

/** Button that asks for the type of the new field. */
defineProps<{ label: string; ariaLabel?: string; small?: boolean; testid: string }>()
const emit = defineEmits<{ add: [type: FieldType] }>()
const { t } = useI18n()
const files = inject(canTakeFiles, null)
const types = computed(() => fieldTypes.filter((type) => type !== 'file' || files?.value))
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
      v-for="type in types"
      :key="type"
      :data-testid="`${testid}-${type}`"
      @select="emit('add', type)"
    >
      <component :is="fieldIcons[type]" aria-hidden="true" />
      {{ t(`bookingPages.fields.types.${type}`) }}
    </UiMenuItem>
  </UiMenu>
</template>
