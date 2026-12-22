<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQuery } from '@tanstack/vue-query'
import { ChevronLeft, ChevronRight, Globe } from '@lucide/vue'
import type { BookingSlotResponse, PublicBookingPageResponse } from '@scalendarplus/api-client'
import { UiAlert, UiButton, UiNativeSelect, UiSpinner } from '@scalendarplus/ui'
import { api } from '@/api'
import { bookingKeys } from '@/composables/booking'
import { ApiError, call } from '@/lib/apiError'
import { addMonths, firstDayOfWeek, monthRange, monthWeeks, slotsByDate } from '@/lib/bookingSlots'
import { errorMessage, isApiError } from '@/lib/errorMessages'
import { availableTimeZones } from '@/lib/timeZones'

/** Month calendar with the days that have free times, and the times of the chosen day. */
const props = defineProps<{ page: PublicBookingPageResponse }>()
const emit = defineEmits<{ pick: [slot: BookingSlotResponse] }>()
const timeZone = defineModel<string>('timeZone', { required: true })
const { t, locale } = useI18n()

const month = ref(props.page.firstDate.slice(0, 7))
const day = ref<string | null>(null)
/** Until the guest changes the month themselves, skip months without free times. */
const searching = ref(true)

const range = computed(() => monthRange(month.value, props.page.firstDate, props.page.lastDate))
const query = useQuery(
  computed(() => ({
    queryKey: [...bookingKeys.slots(props.page.slug), range.value] as const,
    queryFn: async () =>
      (
        await call(
          api.GET('/api/v1/public/booking-pages/{slug}/slots', {
            params: { path: { slug: props.page.slug }, query: range.value! },
          }),
        )
      ).data.items,
    enabled: range.value !== null,
    staleTime: 30_000,
    retry: (count: number, error: unknown) => !(error instanceof ApiError) && count < 2,
  })),
)

const days = computed(() => slotsByDate(query.data.value ?? [], timeZone.value))
const freeDays = computed(() => [...days.value.keys()].filter((d) => d.startsWith(month.value)))
const lastMonth = computed(() => props.page.lastDate.slice(0, 7))
const canGoBack = computed(() => month.value > props.page.firstDate.slice(0, 7))
const canGoOn = computed(() => month.value < lastMonth.value)

watch(
  [() => query.data.value, freeDays],
  ([data, free]) => {
    if (!data) return
    if (free.length === 0 && searching.value && canGoOn.value) {
      month.value = addMonths(month.value, 1)
      return
    }
    searching.value = false
    if (!day.value || !free.includes(day.value)) day.value = free[0] ?? null
  },
  { immediate: true },
)

function go(offset: number) {
  searching.value = false
  day.value = null
  month.value = addMonths(month.value, offset)
}

const firstDay = firstDayOfWeek()
const weeks = computed(() => monthWeeks(month.value, firstDay))
const utc = (date: string) => new Date(`${date}T12:00:00Z`)
const format = (options: Intl.DateTimeFormatOptions) =>
  computed(() => new Intl.DateTimeFormat(locale.value, options))
const monthFormat = format({ month: 'long', year: 'numeric', timeZone: 'UTC' })
const dayFormat = format({ weekday: 'long', day: 'numeric', month: 'long', timeZone: 'UTC' })
const shortWeekday = format({ weekday: 'short', timeZone: 'UTC' })
const longWeekday = format({ weekday: 'long', timeZone: 'UTC' })
const timeFormat = computed(
  () => new Intl.DateTimeFormat(locale.value, { timeStyle: 'short', timeZone: timeZone.value }),
)
const time = (slot: BookingSlotResponse) => timeFormat.value.format(new Date(slot.start))
/** 1 Nov 2027 is a Monday. */
const weekdayDates = Array.from({ length: 7 }, (_, i) =>
  utc(`2027-11-0${((firstDay - 1 + i) % 7) + 1}`),
)

const timesHeading = ref<HTMLElement>()
async function choose(date: string) {
  day.value = date
  await nextTick()
  timesHeading.value?.scrollIntoView({ block: 'nearest' })
}

const zones = computed(() =>
  [...new Set([timeZone.value, props.page.timeZone, ...availableTimeZones()])]
    .sort()
    .map((value) => ({ value, label: value.replaceAll('_', ' ') })),
)
</script>

<template>
  <div class="flex flex-col gap-5" data-testid="slot-picker">
    <div class="grid gap-6 sm:grid-cols-[minmax(0,1fr)_14rem]">
      <section :aria-label="t('booking.pickDay')">
        <div class="mb-3 flex items-center justify-between">
          <h2 class="text-base font-semibold" aria-live="polite" data-testid="booking-month">
            {{ monthFormat.format(utc(`${month}-01`)) }}
          </h2>
          <div class="flex gap-1">
            <UiButton
              variant="ghost"
              size="icon"
              :disabled="!canGoBack"
              :aria-label="t('booking.previousMonth')"
              data-testid="booking-previous-month"
              @click="go(-1)"
            >
              <ChevronLeft class="size-5" aria-hidden="true" />
            </UiButton>
            <UiButton
              variant="ghost"
              size="icon"
              :disabled="!canGoOn"
              :aria-label="t('booking.nextMonth')"
              data-testid="booking-next-month"
              @click="go(1)"
            >
              <ChevronRight class="size-5" aria-hidden="true" />
            </UiButton>
          </div>
        </div>
        <table class="w-full table-fixed text-center text-sm">
          <thead>
            <tr>
              <th
                v-for="date in weekdayDates"
                :key="date.getTime()"
                scope="col"
                class="pb-2 text-xs font-medium text-on-surface-muted"
              >
                <span aria-hidden="true">{{ shortWeekday.format(date) }}</span>
                <span class="sr-only">{{ longWeekday.format(date) }}</span>
              </th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="(week, w) in weeks" :key="w">
              <td v-for="(date, d) in week" :key="d" class="p-0.5">
                <button
                  v-if="date && days.has(date)"
                  type="button"
                  class="mx-auto flex size-10 items-center justify-center rounded-full font-semibold tabular-nums transition-colors focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-focus"
                  :class="
                    date === day
                      ? 'bg-primary text-on-primary'
                      : 'bg-primary-soft text-on-primary-soft hover:bg-surface-hover'
                  "
                  :aria-label="dayFormat.format(utc(date))"
                  :aria-pressed="date === day"
                  :data-testid="`booking-day-${date}`"
                  @click="choose(date)"
                >
                  {{ Number(date.slice(8)) }}
                </button>
                <span
                  v-else-if="date"
                  class="mx-auto flex size-10 items-center justify-center text-on-surface-muted tabular-nums"
                >
                  {{ Number(date.slice(8)) }}
                </span>
              </td>
            </tr>
          </tbody>
        </table>
      </section>

      <section :aria-label="t('booking.pickTime')" class="min-w-0">
        <div v-if="query.isPending.value && range" class="flex justify-center py-8">
          <UiSpinner class="size-6 text-primary" :label="t('common.loading')" />
        </div>
        <UiAlert v-else-if="query.isError.value" variant="danger" role="alert">
          <div class="flex flex-col items-start gap-2">
            {{
              isApiError(query.error.value, 'service_unavailable')
                ? t('booking.unavailable')
                : errorMessage(t, query.error.value)
            }}
            <UiButton variant="secondary" size="sm" @click="query.refetch()">
              {{ t('common.retry') }}
            </UiButton>
          </div>
        </UiAlert>
        <p
          v-else-if="!day"
          class="py-2 text-sm text-on-surface-muted"
          role="status"
          data-testid="booking-no-times"
        >
          {{ t('booking.noTimes') }}
        </p>
        <template v-else>
          <h3 ref="timesHeading" class="mb-3 text-sm font-semibold">
            {{ dayFormat.format(utc(day)) }}
          </h3>
          <ul
            class="grid max-h-80 grid-cols-3 gap-2 overflow-y-auto p-0.5 sm:grid-cols-1"
            data-testid="booking-times"
          >
            <li v-for="slot in days.get(day)" :key="slot.start">
              <UiButton variant="secondary" block @click="emit('pick', slot)">
                {{ time(slot) }}
              </UiButton>
            </li>
          </ul>
        </template>
      </section>
    </div>

    <label class="flex flex-wrap items-center gap-2 text-sm text-on-surface-muted">
      <Globe class="size-4 shrink-0" aria-hidden="true" />
      {{ t('booking.timeZone') }}
      <UiNativeSelect
        v-model="timeZone"
        :options="zones"
        class="max-w-64"
        data-testid="booking-time-zone"
      />
    </label>
  </div>
</template>
