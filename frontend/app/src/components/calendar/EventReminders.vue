<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import { Trash2 } from '@lucide/vue'
import { UiButton, UiSelect } from '@scalendarplus/ui'
import type { EventResponse } from '@scalendarplus/api-client'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import { useClock } from '@/composables/timeFormat'
import { call } from '@/lib/apiError'
import { errorMessage } from '@/lib/errorMessages'
import { allDayPresets, describeReminder, maxReminders, timedPresets } from '@/lib/reminders'

/** My reminders of an event: private, and saved at once (api.md "Reminders"). */
const props = defineProps<{ event: EventResponse }>()

const { t, locale } = useI18n()
const clock = useClock()
const queryClient = useQueryClient()

const key = computed(() => ['event-reminders', props.event.id])
const reminders = useQuery({
  queryKey: key,
  queryFn: async () =>
    (
      await call(
        api.GET('/api/v1/events/{id}/reminders', { params: { path: { id: props.event.id } } }),
      )
    ).data.minutesBefore,
})
const items = computed(() => reminders.data.value ?? [])
const describe = (minutes: number) =>
  describeReminder(t, locale.value, minutes, props.event.allDay, clock.value)
const options = computed(() =>
  (props.event.allDay ? allDayPresets : timedPresets)
    .filter((m) => !items.value.includes(m))
    .map((m) => ({ value: String(m), label: describe(m) })),
)

const busy = ref(false)
const error = ref<string | null>(null)
watch(
  () => props.event.id,
  () => (error.value = null),
)

async function save(minutesBefore: number[]) {
  const changed = key.value
  busy.value = true
  error.value = null
  try {
    const { data } = await call(
      api.PUT('/api/v1/events/{id}/reminders', {
        params: { path: { id: props.event.id } },
        body: { minutesBefore },
      }),
    )
    queryClient.setQueryData(changed, data.minutesBefore)
  } catch (e) {
    error.value = errorMessage(t, e)
  } finally {
    busy.value = false
  }
}

function add(value: string | undefined) {
  if (value !== undefined) void save([...items.value, Number(value)])
}
</script>

<template>
  <section
    class="mt-3 flex flex-col gap-2 border-t border-border pt-3 text-sm"
    :aria-label="t('reminders.title')"
    data-testid="event-reminders"
  >
    <h3 class="font-medium">{{ t('reminders.title') }}</h3>
    <p class="text-on-surface-muted">
      {{ event.recurrence ? t('reminders.series') : t('reminders.private') }}
      <RouterLink
        :to="{ name: 'settings-notifications' }"
        class="rounded-sm text-primary underline underline-offset-2 focus-visible:outline-2 focus-visible:outline-focus"
        >{{ t('reminders.where') }}</RouterLink
      >
    </p>
    <FormAlert
      :message="error ?? (reminders.error.value ? errorMessage(t, reminders.error.value) : null)"
    />
    <ul v-if="items.length" class="flex flex-col gap-1">
      <li
        v-for="minutes in items"
        :key="minutes"
        class="flex min-h-8 items-center gap-2"
        :data-testid="`reminder-${minutes}`"
      >
        <span class="flex-1">{{ describe(minutes) }}</span>
        <UiButton
          variant="ghost"
          size="icon"
          :disabled="busy"
          :aria-label="t('reminders.remove', { reminder: describe(minutes) })"
          @click="save(items.filter((m) => m !== minutes))"
        >
          <Trash2 class="size-4" aria-hidden="true" />
        </UiButton>
      </li>
    </ul>
    <UiSelect
      v-if="reminders.isSuccess.value && items.length < maxReminders && options.length"
      :model-value="undefined"
      :options="options"
      :placeholder="t('reminders.addPlaceholder')"
      :aria-label="t('reminders.add')"
      :disabled="busy"
      testid="reminder-add"
      @update:model-value="add"
    />
  </section>
</template>
