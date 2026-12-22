<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { Plus, X } from '@lucide/vue'
import { UiButton } from '@scalendarplus/ui'
import TimeInput from '@/components/TimeInput.vue'
import type { TimeRange } from '@/lib/bookingPage'

/** Time ranges of a day; none = closed. */
defineProps<{ label: string; error?: string | null; testid: string }>()
const model = defineModel<TimeRange[]>({ required: true })
const { t } = useI18n()

const maxRanges = 10

function add() {
  // After a break: an hour after the last range, else office hours.
  const last = model.value.at(-1)?.end
  const hour = last ? Number(last.slice(0, 2)) + 1 : 9
  const time = (h: number) => `${String(Math.min(h, 23)).padStart(2, '0')}:00`
  model.value = [
    ...model.value,
    last ? { start: time(hour), end: time(hour + 2) } : { start: '09:00', end: '17:00' },
  ]
}
const change = (index: number, patch: Partial<TimeRange>) =>
  (model.value = model.value.map((r, i) => (i === index ? { ...r, ...patch } : r)))
const remove = (index: number) => (model.value = model.value.filter((_, i) => i !== index))
/** `24:00` (end of the day) is midnight in a time input. */
const shown = (time: string) => (time === '24:00' ? '00:00' : time)
const end = (time: string) => (time === '00:00' ? '24:00' : time)
</script>

<template>
  <div class="flex min-w-0 flex-1 flex-col gap-2" role="group" :aria-label="label">
    <p v-if="model.length === 0" class="flex h-10 items-center text-sm text-on-surface-muted">
      {{ t('bookingPages.hours.closed') }}
    </p>
    <div v-for="(range, i) in model" :key="i" class="flex items-center gap-1 sm:gap-2">
      <div class="min-w-0 flex-1">
        <TimeInput
          class="max-sm:px-2"
          :model-value="range.start"
          :invalid="!!error"
          :aria-label="t('bookingPages.hours.from', { day: label })"
          :data-testid="`${testid}-start-${i}`"
          @update:model-value="change(i, { start: $event ?? '' })"
        />
      </div>
      <span aria-hidden="true">–</span>
      <div class="min-w-0 flex-1">
        <TimeInput
          class="max-sm:px-2"
          :model-value="shown(range.end)"
          :invalid="!!error"
          :aria-label="t('bookingPages.hours.to', { day: label })"
          :data-testid="`${testid}-end-${i}`"
          @update:model-value="change(i, { end: end($event ?? '') })"
        />
      </div>
      <UiButton
        variant="ghost"
        size="icon"
        class="shrink-0"
        :aria-label="t('bookingPages.hours.remove', { day: label })"
        @click="remove(i)"
      >
        <X class="size-4" aria-hidden="true" />
      </UiButton>
    </div>
    <p v-if="error" class="text-sm text-on-danger-soft" data-testid="field-error">{{ error }}</p>
    <UiButton
      v-if="model.length < maxRanges"
      variant="ghost"
      size="sm"
      class="self-start"
      :aria-label="t('bookingPages.hours.add', { day: label })"
      :data-testid="`${testid}-add`"
      @click="add"
    >
      <Plus class="size-4" aria-hidden="true" />{{ t('bookingPages.hours.addShort') }}
    </UiButton>
  </div>
</template>
