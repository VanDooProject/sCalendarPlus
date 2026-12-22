<script setup lang="ts">
import { Temporal } from 'temporal-polyfill'
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { ChevronLeft, ChevronRight } from '@lucide/vue'
import { UiAlert, UiButton } from '@scalendarplus/ui'
import { useAvailability } from '@/composables/availability'
import { useCurrentGroup } from '@/composables/currentGroup'
import { useMembers } from '@/composables/groups'
import { useSession } from '@/composables/session'
import { useClock } from '@/composables/timeFormat'
import { daySegments, mergeBusy, type BusyBlock } from '@/lib/availability'
import {
  firstDayOf,
  parseDate,
  shiftDate,
  startOfWeek,
  today,
  visibleRange,
} from '@/lib/calendarView'
import { isApiError } from '@/lib/errorMessages'

/** One week of busy times: the group's own events, every member, and all of them together. */
const { t, locale } = useI18n()
const clock = useClock()
const route = useRoute()
const router = useRouter()
const { user } = useSession()
const { id, group } = useCurrentGroup()
const members = useMembers(id)

const timeZone = computed(() => user.value?.timeZone ?? 'UTC')
const firstDay = computed(() => firstDayOf(user.value?.weekStart))
const date = computed(() => parseDate(route.query.date) ?? today(timeZone.value))
const days = computed(() => {
  const start = startOfWeek(date.value, firstDay.value)
  return Array.from({ length: 7 }, (_, i) => start.add({ days: i }))
})

function go(to: Temporal.PlainDate) {
  void router.push({ query: { ...route.query, date: to.toString() } })
}

const membersHidden = computed(() => isApiError(members.error.value, 'insufficient_permission'))
const people = computed(() =>
  [...(members.data.value ?? [])].sort((a, b) => a.displayName.localeCompare(b.displayName)),
)

const availability = useAvailability(() => ({
  // Wait for the members, so that the table appears once.
  principals: members.isPending.value
    ? []
    : [
        { type: 'group', id: id.value },
        ...people.value.map((m) => ({ type: 'user', id: m.userId })),
      ],
  ...visibleRange('week', date.value, firstDay.value, timeZone.value),
  timeZone: timeZone.value,
}))

interface Row {
  key: string
  name: string
  known: boolean
  busy: BusyBlock[]
}
const rows = computed<Row[]>(() => {
  const items = new Map(
    (availability.data.value?.items ?? []).map((i) => [`${i.principal.type}:${i.principal.id}`, i]),
  )
  const row = (key: string, name: string): Row => ({
    key,
    name,
    known: items.get(key)?.known ?? false,
    busy: items.get(key)?.busy ?? [],
  })
  const single = [
    row(`group:${id.value}`, t('groups.availability.groupRow')),
    ...people.value.map((m) => row(`user:${m.userId}`, m.displayName)),
  ]
  const all: Row = {
    key: 'all',
    name: t('groups.availability.anyone'),
    known: single.some((r) => r.known),
    busy: mergeBusy(single.map((r) => r.busy)),
  }
  return [all, ...single]
})
const unknownCount = computed(() => rows.value.filter((r) => !r.known && r.key !== 'all').length)

const utcDate = (day: Temporal.PlainDate) => new Date(`${day.toString()}T00:00:00Z`)
const dayFormat = computed(
  () =>
    new Intl.DateTimeFormat(locale.value, {
      weekday: 'short',
      day: 'numeric',
      month: 'numeric',
      timeZone: 'UTC',
    }),
)
const rangeFormat = computed(
  () =>
    new Intl.DateTimeFormat(locale.value, {
      day: 'numeric',
      month: 'long',
      year: 'numeric',
      timeZone: 'UTC',
    }),
)
const timeFormat = computed(
  () =>
    new Intl.DateTimeFormat(locale.value, {
      hour: 'numeric',
      minute: '2-digit',
      timeZone: timeZone.value,
      ...clock.value,
    }),
)
const title = computed(() =>
  rangeFormat.value.formatRange(utcDate(days.value[0]!), utcDate(days.value[6]!)),
)

/** The cells of a row: bars to draw and the same as text (tooltip, screen readers). */
const cells = (row: Row) =>
  days.value.map((day) => {
    const segments = daySegments(row.busy, day, timeZone.value)
    const times = segments
      .map((s) =>
        s.width > 99.9
          ? t('groups.availability.wholeDay')
          : timeFormat.value.formatRange(s.start, s.end),
      )
      .join(', ')
    return {
      day: day.toString(),
      segments,
      label: times ? t('groups.availability.busyAt', { times }) : t('groups.availability.free'),
    }
  })
const loading = computed(() => members.isPending.value || availability.isPending.value)
const failed = computed(
  () => (members.isError.value && !membersHidden.value) || availability.isError.value,
)
function retry() {
  if (members.isError.value) void members.refetch()
  if (availability.isError.value) void availability.refetch()
}
</script>

<template>
  <section class="flex flex-col gap-4" aria-labelledby="availability-title">
    <div class="flex flex-wrap items-center justify-between gap-3">
      <h2 id="availability-title" class="text-base font-semibold" data-testid="availability-title">
        {{ title }}
      </h2>
      <div class="flex items-center gap-2">
        <UiButton
          variant="secondary"
          size="sm"
          data-testid="availability-today"
          @click="go(today(timeZone))"
        >
          {{ t('calendar.today') }}
        </UiButton>
        <UiButton
          variant="ghost"
          size="icon"
          :aria-label="t('groups.availability.previous')"
          data-testid="availability-previous"
          @click="go(shiftDate('week', date, -1))"
        >
          <ChevronLeft class="size-5" aria-hidden="true" />
        </UiButton>
        <UiButton
          variant="ghost"
          size="icon"
          :aria-label="t('groups.availability.next')"
          data-testid="availability-next"
          @click="go(shiftDate('week', date, 1))"
        >
          <ChevronRight class="size-5" aria-hidden="true" />
        </UiButton>
      </div>
    </div>

    <div
      v-if="failed"
      class="flex flex-col items-start gap-3 rounded-2xl border border-border bg-surface-raised p-5 text-sm"
      role="alert"
    >
      <p>{{ t('groups.availability.loadError') }}</p>
      <UiButton variant="secondary" size="sm" @click="retry">{{ t('common.retry') }}</UiButton>
    </div>

    <div v-else-if="loading" class="h-48 animate-pulse rounded-2xl bg-surface-hover" />

    <template v-else>
      <UiAlert v-if="availability.data.value?.truncated" variant="warning" role="status">
        {{ t('groups.availability.truncated') }}
      </UiAlert>
      <p v-if="membersHidden" class="text-sm text-on-surface-muted">
        {{ t('groups.members.hidden') }}
      </p>

      <!-- Focusable: seven days don't fit on a phone, and keyboards have to scroll them too. -->
      <div
        class="overflow-x-auto rounded-2xl border border-border bg-surface-raised shadow-xs focus-visible:outline-2 focus-visible:outline-focus"
        tabindex="0"
        role="region"
        aria-labelledby="availability-title"
      >
        <table
          class="w-full min-w-[44rem] table-fixed border-collapse text-sm"
          data-testid="availability-table"
          :aria-busy="availability.isPlaceholderData.value"
        >
          <caption class="sr-only">
            {{
              t('groups.availability.caption', { group: group?.name ?? '' })
            }}
          </caption>
          <thead>
            <tr class="border-b border-border">
              <th scope="col" class="sticky left-0 w-32 bg-surface-raised px-3 py-2 text-left">
                <span class="sr-only">{{ t('groups.availability.who') }}</span>
              </th>
              <th
                v-for="day in days"
                :key="day.toString()"
                scope="col"
                class="border-l border-border px-1 py-2 text-xs font-medium"
                :class="day.equals(today(timeZone)) ? 'text-on-surface' : 'text-on-surface-muted'"
              >
                {{ dayFormat.format(utcDate(day)) }}
              </th>
            </tr>
          </thead>
          <tbody class="divide-y divide-border">
            <tr
              v-for="row in rows"
              :key="row.key"
              :data-testid="`availability-row-${row.key}`"
              :class="row.key === 'all' ? 'font-semibold' : ''"
            >
              <th
                scope="row"
                class="sticky left-0 z-10 truncate bg-surface-raised px-3 py-2 text-left"
                :class="row.key === 'all' ? 'font-semibold' : 'font-medium'"
              >
                {{ row.name }}
              </th>
              <td
                v-if="!row.known"
                :colspan="7"
                class="border-l border-border px-3 py-2 text-on-surface-muted"
              >
                {{ t('groups.availability.unknown') }}
              </td>
              <template v-else>
                <td
                  v-for="cell in cells(row)"
                  :key="cell.day"
                  class="relative h-10 border-l border-border p-0"
                  :title="cell.label"
                >
                  <span class="sr-only">{{ cell.label }}</span>
                  <!-- 6:00, 12:00 and 18:00 -->
                  <span
                    v-for="mark in [25, 50, 75]"
                    :key="mark"
                    class="absolute inset-y-0 w-px bg-border"
                    :style="{ left: `${mark}%` }"
                    aria-hidden="true"
                  />
                  <span
                    v-for="segment in cell.segments"
                    :key="segment.left"
                    class="absolute inset-y-2 min-w-0.5 rounded-sm bg-primary"
                    :style="{ left: `${segment.left}%`, width: `${segment.width}%` }"
                    aria-hidden="true"
                    data-testid="busy-block"
                  />
                </td>
              </template>
            </tr>
          </tbody>
        </table>
      </div>
      <p class="text-sm text-on-surface-muted" data-testid="availability-hint">
        {{ t('groups.availability.hint') }}
        <template v-if="unknownCount">
          {{ t('groups.availability.unknownHint', unknownCount) }}
        </template>
      </p>
    </template>
  </section>
</template>
