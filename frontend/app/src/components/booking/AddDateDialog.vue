<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import type { BookingPageResponse } from '@scalendarplus/api-client'
import { UiButton, UiDialog, UiField, UiInput, UiNativeSelect, useToast } from '@scalendarplus/ui'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import TimeInput from '@/components/TimeInput.vue'
import { bookingKeys } from '@/composables/booking'
import { useClock } from '@/composables/timeFormat'
import { call } from '@/lib/apiError'
import { dateRange, repeatRule, repeats, type Repeat } from '@/lib/bookingDates'
import { number, rangeError, type PageError } from '@/lib/bookingPage'
import { calendarErrorMessage } from '@/lib/calendarLevels'
import { isApiError } from '@/lib/errorMessages'

/** Opens registration for an event of the page's calendar: an existing one, or one created here. */
const props = defineProps<{ page: BookingPageResponse; linked: readonly string[] }>()
const open = defineModel<boolean>('open', { required: true })
const { t, locale } = useI18n()
const clock = useClock()
const toast = useToast()
const queryClient = useQueryClient()

/** Value of the choice "a new event". */
const createNew = 'new'
const empty = () => ({
  event: createNew,
  title: props.page.title,
  date: '',
  start: '18:00',
  end: '20:00',
  repeat: 'none' as Repeat,
  count: '',
  max: '',
})
const draft = ref(empty())
const errors = ref<Record<string, PageError>>({})
const formError = ref<string | null>(null)
const pending = ref(false)
const form = ref<HTMLFormElement>()
/** Created, but not linked yet: a second attempt must not create it again. */
const created = ref<string | null>(null)
watch(open, (value) => {
  if (!value) return
  draft.value = empty()
  errors.value = {}
  formError.value = created.value = null
})

const day = 86_400_000
/** Series come once (without `expand`), whichever occurrence is in the coming year. */
const events = useQuery(
  computed(() => ({
    queryKey: ['events', 'linkable', props.page.calendarId],
    queryFn: async () => {
      const now = Date.now()
      const { data } = await call(
        api.GET('/api/v1/events', {
          params: {
            query: {
              from: new Date(now).toISOString(),
              to: new Date(now + 365 * day).toISOString(),
              calendarIds: [props.page.calendarId],
            },
          },
        }),
      )
      return data.items
    },
    enabled: open.value,
  })),
)
const options = computed(() => [
  { value: createNew, label: t('bookingPages.dates.newEvent') },
  ...(events.data.value ?? [])
    .filter((e) => !e.allDay && e.start.utc && e.end.utc && !props.linked.includes(e.id))
    .map((e) => ({
      value: e.id,
      label: `${e.title ?? ''} · ${
        e.recurrence
          ? t('calendar.details.recurring')
          : dateRange(
              { start: e.start.utc!, end: e.end.utc! },
              locale.value,
              props.page.timeZone,
              clock.value,
            )
      }`,
    })),
])
const repeatOptions = computed(() =>
  repeats.map((value) => ({ value, label: t(`bookingPages.dates.repeats.${value}`) })),
)

const message = (member: string) => {
  const error = errors.value[member]
  return error ? t(`bookingPages.errors.${error.key}`, error.params ?? {}) : undefined
}

function validate(): Record<string, PageError> {
  const d = draft.value
  const found: Record<string, PageError> = {}
  const max = rangeError(d.max, 1, 10_000, { optional: true })
  if (max) found.max = max
  if (d.event !== createNew) return found
  if (!d.title.trim()) found.title = { key: 'required' }
  if (!d.date) found.date = { key: 'required' }
  if (!d.start || !d.end) found.end = { key: 'required' }
  const count = rangeError(d.count, 2, 500, { optional: true })
  if (d.repeat !== 'none' && count) found.count = count
  return found
}

async function create() {
  const d = draft.value
  // An end before the start is on the next day.
  const lastDay =
    d.end <= d.start
      ? new Date(Date.parse(`${d.date}T00:00:00Z`) + day).toISOString().slice(0, 10)
      : d.date
  const rrule = repeatRule(d.repeat, number(d.count))
  const { data } = await call(
    api.POST('/api/v1/events', {
      body: {
        calendarId: props.page.calendarId,
        title: d.title.trim(),
        location: props.page.location,
        start: { dateTime: `${d.date}T${d.start}:00`, timeZone: props.page.timeZone },
        end: { dateTime: `${lastDay}T${d.end}:00`, timeZone: props.page.timeZone },
        recurrence: rrule ? { rrule } : null,
      },
    }),
  )
  return data.id
}

async function submit() {
  formError.value = null
  errors.value = validate()
  if (Object.keys(errors.value).length > 0) {
    await nextTick()
    form.value?.querySelector<HTMLElement>('[aria-invalid="true"]')?.focus()
    return
  }
  pending.value = true
  try {
    const eventId =
      draft.value.event === createNew ? (created.value ??= await create()) : draft.value.event
    const { data } = await call(
      api.PUT('/api/v1/booking-pages/{id}/events/{eventId}', {
        params: { path: { id: props.page.id, eventId } },
        body: { maxAttendees: number(draft.value.max) },
      }),
    )
    queryClient.setQueryData(bookingKeys.dates(props.page.id), data)
    open.value = false
    toast.success(t('bookingPages.dates.added'))
  } catch (error) {
    formError.value = isApiError(error, 'conflict')
      ? t('bookingPages.dates.linkedElsewhere')
      : calendarErrorMessage(t, error)
  } finally {
    pending.value = false
    void queryClient.invalidateQueries({ queryKey: ['events'] })
  }
}
</script>

<template>
  <UiDialog
    v-model:open="open"
    :title="t('bookingPages.dates.add')"
    :description="t('bookingPages.dates.addText')"
    :close-label="t('common.close')"
    testid="booking-date-dialog"
  >
    <form
      id="booking-date-form"
      ref="form"
      novalidate
      class="flex flex-col gap-5"
      data-testid="booking-date-form"
      @submit.prevent="submit"
    >
      <UiField :label="t('bookingPages.dates.event')">
        <UiNativeSelect
          v-model="draft.event"
          :options="options"
          :disabled="created !== null"
          data-testid="booking-date-event"
        />
      </UiField>
      <template v-if="draft.event === createNew">
        <UiField :label="t('bookingPages.general.name')" :errors="message('title')" required>
          <UiInput
            v-model="draft.title"
            maxlength="500"
            autocomplete="off"
            data-testid="booking-date-title"
          />
        </UiField>
        <div class="grid grid-cols-2 gap-4 sm:grid-cols-3">
          <UiField
            class="col-span-2 sm:col-span-1"
            :label="t('bookingPages.hours.date')"
            :errors="message('date')"
            required
          >
            <UiInput v-model="draft.date" type="date" data-testid="booking-date-date" />
          </UiField>
          <UiField :label="t('bookingPages.dates.start')" required>
            <TimeInput v-model="draft.start" data-testid="booking-date-start" />
          </UiField>
          <UiField :label="t('bookingPages.dates.end')" :errors="message('end')" required>
            <TimeInput v-model="draft.end" data-testid="booking-date-end" />
          </UiField>
        </div>
        <p class="-mt-3 text-sm text-on-surface-muted">
          {{ t('booking.timeZone') }}: {{ page.timeZone.replaceAll('_', ' ') }}
        </p>
        <div class="grid gap-4 sm:grid-cols-2">
          <UiField :label="t('bookingPages.dates.repeat')">
            <UiNativeSelect
              v-model="draft.repeat"
              :options="repeatOptions"
              data-testid="booking-date-repeat"
            />
          </UiField>
          <UiField
            v-if="draft.repeat !== 'none'"
            :label="t('bookingPages.dates.count')"
            :hint="t('bookingPages.dates.countHint')"
            :errors="message('count')"
          >
            <UiInput
              v-model="draft.count"
              inputmode="numeric"
              autocomplete="off"
              data-testid="booking-date-count"
            />
          </UiField>
        </div>
      </template>
      <UiField
        :label="t('bookingPages.registration.maxAttendees')"
        :hint="
          page.maxAttendees
            ? t('bookingPages.dates.maxHint', { count: page.maxAttendees })
            : t('bookingPages.registration.maxAttendeesHint')
        "
        :errors="message('max')"
      >
        <UiInput
          v-model="draft.max"
          inputmode="numeric"
          autocomplete="off"
          :placeholder="page.maxAttendees ? String(page.maxAttendees) : ''"
          data-testid="booking-date-max"
        />
      </UiField>
      <FormAlert :message="formError" />
    </form>
    <template #footer>
      <UiButton variant="ghost" @click="open = false">{{ t('common.cancel') }}</UiButton>
      <UiButton
        type="submit"
        form="booking-date-form"
        :loading="pending"
        data-testid="booking-date-save"
      >
        {{ t('bookingPages.dates.add') }}
      </UiButton>
    </template>
  </UiDialog>
</template>
