<script setup lang="ts">
import { ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { UiInput } from '@scalendarplus/ui'
import { useClock } from '@/composables/timeFormat'
import { formatWallTime, parseWallTime } from '@/lib/timeFormat'

/**
 * A wall time (`HH:mm`; empty when missing or not a time). Browsers show `<input type="time">` in
 * the clock of their own language and pages cannot change that, so a chosen clock uses a text field.
 */
const model = defineModel<string>({ default: '' })

const { locale } = useI18n()
const clock = useClock()

const format = (time: string) => (time ? formatWallTime(time, locale.value, clock.value) : '')
const text = ref(format(model.value))

watch([model, clock, locale], () => {
  // Emptied by a text that is not a time: leave it there to be corrected.
  if (model.value) text.value = format(model.value)
})

function commit() {
  const time = parseWallTime(text.value)
  model.value = time ?? ''
  if (time) text.value = format(time)
}
</script>

<template>
  <UiInput
    v-if="clock.hourCycle"
    v-model="text"
    type="text"
    autocomplete="off"
    :placeholder="formatWallTime('09:00', locale, clock)"
    @change="commit"
  />
  <UiInput v-else v-model="model" type="time" />
</template>
