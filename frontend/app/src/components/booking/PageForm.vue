<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { Plus, X } from '@lucide/vue'
import {
  UiButton,
  UiCheckbox,
  UiField,
  UiInput,
  UiNativeSelect,
  UiSelect,
  UiTextarea,
} from '@scalenderplus/ui'
import type { SaveBookingPageRequest } from '@scalenderplus/api-client'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import TimeZonePicker from '@/components/TimeZonePicker.vue'
import { useCalendars } from '@/composables/calendars'
import { ApiError } from '@/lib/apiError'
import {
  toRequest,
  validatePage,
  weekdays,
  type PageDraft,
  type PageError,
} from '@/lib/bookingPage'
import { calendarErrorMessage, canManageCalendar } from '@/lib/calendarLevels'
import { countryOptions } from '@/lib/countries'
import FieldsEditor from './FieldsEditor.vue'
import RangesEditor from './RangesEditor.vue'

/** All settings of a booking page, for creating and changing it. */
const props = defineProps<{
  initial: PageDraft
  isNew: boolean
  submitLabel: string
  /** Sends the request; thrown problems are shown in the form. */
  save: (draft: PageDraft, body: SaveBookingPageRequest) => Promise<void>
}>()
const { t, locale } = useI18n()

const copy = (value: PageDraft): PageDraft => JSON.parse(JSON.stringify(value)) as PageDraft
const draft = ref(copy(props.initial))
const base = ref(JSON.stringify(props.initial))
const dirty = computed(() => JSON.stringify(draft.value) !== base.value)
function reset(value: PageDraft) {
  draft.value = copy(value)
  base.value = JSON.stringify(value)
  errors.value = {}
}
// Follow the stored page (after saving, or a reload) while nothing is unsaved.
watch(
  () => props.initial,
  (value) => {
    if (!dirty.value || pending.value) reset(value)
  },
)

const calendars = useCalendars()
const calendarOptions = computed(() =>
  (calendars.data.value ?? [])
    .filter((c) => canManageCalendar(c.myLevel) && !c.frozen)
    .map((c) => ({ value: c.id, label: c.name })),
)
const otherCalendars = computed(() => {
  const known = (calendars.data.value ?? []).map((c) => ({ id: c.id, name: c.name }))
  // Added by another manager and not visible to me: kept unless removed.
  const hidden = draft.value.busyCalendarIds
    .filter((id) => calendars.data.value && !known.some((c) => c.id === id))
    .map((id) => ({ id, name: t('bookingPages.availability.hiddenCalendar') }))
  return [...known.filter((c) => c.id !== draft.value.calendarId), ...hidden]
})
function toggleBusy(id: string, on: boolean) {
  const rest = draft.value.busyCalendarIds.filter((c) => c !== id)
  draft.value.busyCalendarIds = on ? [...rest, id] : rest
}

const countries = computed(() => countryOptions(locale.value))
const weekday = (index: number) =>
  // 1 Nov 2027 is a Monday.
  new Intl.DateTimeFormat(locale.value, { weekday: 'long', timeZone: 'UTC' }).format(
    new Date(`2027-11-0${index + 1}T12:00:00Z`),
  )

const form = ref<HTMLFormElement>()
const pending = ref(false)
const formError = ref<string | null>(null)
const errors = ref<Record<string, PageError | string>>({})
const message = (path: string) => {
  const error = errors.value[path]
  if (!error) return null
  return typeof error === 'string'
    ? error
    : t(`bookingPages.errors.${error.key}`, error.params ?? {})
}
watch(
  draft,
  () => {
    // Shown messages follow the edits; new ones wait for the next save.
    if (pending.value) return
    const found = validatePage(draft.value)
    errors.value = Object.fromEntries(
      Object.entries(errors.value).filter(([path, e]) => typeof e !== 'string' && found[path]),
    )
  },
  { deep: true },
)

/** Members of the api's problem that are named differently here. */
const apiNames: Record<string, string> = {
  durationMinutes: 'duration',
  slotIntervalMinutes: 'interval',
  bufferBeforeMinutes: 'bufferBefore',
  bufferAfterMinutes: 'bufferAfter',
  minNoticeMinutes: 'noticeHours',
}

async function showErrors(found: Record<string, PageError | string>) {
  errors.value = found
  formError.value = t('errors.checkFields')
  await nextTick()
  const first =
    form.value?.querySelector<HTMLElement>('[aria-invalid="true"]') ??
    form.value?.querySelector<HTMLElement>('[data-testid="field-error"]')
  first?.focus()
  first?.scrollIntoView({ block: 'center' })
}

async function submit() {
  formError.value = null
  const found = validatePage(draft.value)
  if (Object.keys(found).length > 0) return showErrors(found)
  pending.value = true
  try {
    await props.save(draft.value, toRequest(draft.value))
  } catch (error) {
    const fields = error instanceof ApiError ? Object.entries(error.fieldErrors) : []
    if (fields.length === 0) {
      formError.value = calendarErrorMessage(t, error)
      return
    }
    const known = Object.fromEntries(
      fields.map(([path, texts]) => [
        apiNames[path] ?? path,
        path === 'slug' ? t('bookingPages.errors.slugTaken') : texts.join(' '),
      ]),
    )
    await showErrors(known)
    // What no control shows (e.g. `fields[2].key`) goes to the top.
    const rest = Object.entries(known).filter(([path]) => /[[\]]|^(fields|dateHours)$/.test(path))
    if (rest.length > 0) formError.value = rest.map(([, text]) => text).join(' ')
  } finally {
    pending.value = false
  }
}

const numbers = [
  { member: 'duration', group: 'time' },
  { member: 'interval', group: 'time' },
  { member: 'bufferBefore', group: 'buffer' },
  { member: 'bufferAfter', group: 'buffer' },
  { member: 'noticeHours', group: 'limit' },
  { member: 'maxDaysAhead', group: 'limit' },
  { member: 'maxPerDay', group: 'limit' },
] as const
const groups = ['time', 'buffer', 'limit'] as const
</script>

<template>
  <form
    ref="form"
    novalidate
    class="flex flex-col gap-6"
    data-testid="booking-page-form"
    @submit.prevent="submit"
  >
    <SettingsCard
      :title="t('bookingPages.general.title')"
      :description="t('bookingPages.general.description')"
    >
      <div class="flex flex-col gap-5">
        <UiField
          v-if="isNew"
          :label="t('bookingPages.general.calendar')"
          :hint="t('bookingPages.general.calendarHint')"
          :errors="message('calendarId')"
          required
        >
          <UiSelect
            v-model="draft.calendarId"
            :options="calendarOptions"
            :placeholder="t('booking.choose')"
            testid="booking-page-calendar"
          />
        </UiField>
        <UiField
          :label="t('bookingPages.general.name')"
          :hint="t('bookingPages.general.nameHint')"
          :errors="message('title')"
          required
        >
          <UiInput
            v-model="draft.title"
            maxlength="200"
            autocomplete="off"
            data-testid="booking-page-title"
          />
        </UiField>
        <UiField
          :label="t('bookingPages.general.slug')"
          :hint="t('bookingPages.general.slugHint')"
          :errors="message('slug')"
        >
          <UiInput
            v-model="draft.slug"
            maxlength="60"
            autocomplete="off"
            autocapitalize="none"
            spellcheck="false"
            data-testid="booking-page-slug"
          >
            <template #leading><span class="text-sm">/book/</span></template>
          </UiInput>
        </UiField>
        <UiField :label="t('bookingPages.general.text')" :errors="message('description')">
          <UiTextarea
            v-model="draft.description"
            maxlength="4000"
            rows="3"
            data-testid="booking-page-description"
          />
        </UiField>
        <UiField
          :label="t('bookingPages.general.location')"
          :hint="t('bookingPages.general.locationHint')"
          :errors="message('location')"
        >
          <UiInput
            v-model="draft.location"
            maxlength="500"
            autocomplete="off"
            data-testid="booking-page-location"
          />
        </UiField>
        <UiCheckbox
          v-model="draft.active"
          :label="t('bookingPages.general.active')"
          :description="t('bookingPages.general.activeHint')"
          data-testid="booking-page-active"
        />
      </div>
    </SettingsCard>

    <SettingsCard
      :title="t('bookingPages.availability.title')"
      :description="t('bookingPages.availability.description')"
    >
      <div class="flex flex-col gap-6">
        <div v-for="group in groups" :key="group" class="grid gap-5 sm:grid-cols-2">
          <UiField
            v-for="{ member } in numbers.filter((n) => n.group === group)"
            :key="member"
            :label="t(`bookingPages.availability.${member}`)"
            :hint="t(`bookingPages.availability.${member}Hint`)"
            :errors="message(member)"
          >
            <UiInput
              v-model="draft[member]"
              inputmode="decimal"
              autocomplete="off"
              :data-testid="`booking-page-${member}`"
            />
          </UiField>
        </div>
        <UiField :label="t('bookingPages.availability.timeZone')" :errors="message('timeZone')">
          <TimeZonePicker v-model="draft.timeZone" />
        </UiField>

        <fieldset class="flex min-w-0 flex-col gap-3">
          <legend class="mb-2 text-sm font-medium">{{ t('bookingPages.hours.weekly') }}</legend>
          <div
            v-for="(day, i) in weekdays"
            :key="day"
            class="flex flex-col gap-1 border-b border-border pb-3 last:border-0 sm:flex-row sm:gap-4"
          >
            <span class="w-28 shrink-0 text-sm font-medium sm:pt-2.5" aria-hidden="true">
              {{ weekday(i) }}
            </span>
            <RangesEditor
              v-model="draft.weekly[day]"
              :label="weekday(i)"
              :error="message(`weekly.${day}`)"
              :testid="`booking-hours-${day}`"
            />
          </div>
        </fieldset>

        <fieldset class="flex min-w-0 flex-col gap-3">
          <legend class="text-sm font-medium">{{ t('bookingPages.hours.dates') }}</legend>
          <p class="text-sm text-on-surface-muted">{{ t('bookingPages.hours.datesHint') }}</p>
          <div
            v-for="(entry, i) in draft.dates"
            :key="i"
            class="flex flex-col gap-2 border-b border-border pb-3 sm:flex-row sm:gap-4"
          >
            <div class="flex items-start gap-1 sm:w-52">
              <UiInput
                v-model="entry.date"
                type="date"
                :invalid="!!message(`dates.${i}`)"
                :aria-label="t('bookingPages.hours.date')"
                :data-testid="`booking-date-${i}`"
              />
              <UiButton
                variant="ghost"
                size="icon"
                :aria-label="t('bookingPages.hours.removeDate', { date: entry.date })"
                @click="draft.dates.splice(i, 1)"
              >
                <X class="size-4" aria-hidden="true" />
              </UiButton>
            </div>
            <RangesEditor
              v-model="entry.ranges"
              :label="entry.date || t('bookingPages.hours.date')"
              :error="message(`dates.${i}`)"
              :testid="`booking-date-${i}`"
            />
          </div>
          <UiButton
            variant="secondary"
            size="sm"
            class="self-start"
            data-testid="booking-date-add"
            @click="draft.dates.push({ date: '', ranges: [] })"
          >
            <Plus class="size-4" aria-hidden="true" />{{ t('bookingPages.hours.addDate') }}
          </UiButton>
        </fieldset>

        <UiCheckbox
          v-model="draft.allDayEventsBlock"
          :label="t('bookingPages.availability.allDay')"
          :description="t('bookingPages.availability.allDayHint')"
          data-testid="booking-page-all-day"
        />
        <fieldset v-if="otherCalendars.length > 0" class="flex min-w-0 flex-col gap-3">
          <legend class="text-sm font-medium">{{ t('bookingPages.availability.busy') }}</legend>
          <p class="text-sm text-on-surface-muted">{{ t('bookingPages.availability.busyHint') }}</p>
          <UiCheckbox
            v-for="calendar in otherCalendars"
            :key="calendar.id"
            :model-value="draft.busyCalendarIds.includes(calendar.id)"
            :label="calendar.name"
            :data-testid="`booking-busy-${calendar.id}`"
            @update:model-value="toggleBusy(calendar.id, $event === true)"
          />
          <p v-if="message('busyCalendarIds')" class="text-sm text-on-danger-soft">
            {{ message('busyCalendarIds') }}
          </p>
        </fieldset>
      </div>
    </SettingsCard>

    <SettingsCard
      :title="t('bookingPages.fields.title')"
      :description="t('bookingPages.fields.description')"
    >
      <div class="flex flex-col gap-6">
        <FieldsEditor v-model="draft.fields" :message="message" />
        <UiField
          :label="t('bookingPages.fields.country')"
          :hint="t('bookingPages.fields.countryHint')"
          :errors="message('defaultCountry')"
        >
          <UiNativeSelect
            v-model="draft.defaultCountry"
            :options="countries"
            :placeholder="t('bookingPages.fields.noCountry')"
            data-testid="booking-page-country"
          />
        </UiField>
        <UiCheckbox
          v-model="draft.detailsInEvent"
          :label="t('bookingPages.fields.inEvent')"
          :description="t('bookingPages.fields.inEventHint')"
          data-testid="booking-page-details"
        />
      </div>
    </SettingsCard>

    <div class="flex flex-col gap-3">
      <FormAlert :message="formError" />
      <div class="flex justify-end gap-2">
        <UiButton
          v-if="!isNew"
          variant="ghost"
          :disabled="!dirty || pending"
          @click="reset(initial)"
        >
          {{ t('common.discard') }}
        </UiButton>
        <UiButton
          type="submit"
          :disabled="!isNew && !dirty"
          :loading="pending"
          data-testid="booking-page-save"
        >
          {{ submitLabel }}
        </UiButton>
      </div>
    </div>
  </form>
</template>
