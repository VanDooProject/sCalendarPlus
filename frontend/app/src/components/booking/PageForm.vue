<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { Plus, X } from '@lucide/vue'
import {
  UiAlert,
  UiButton,
  UiCheckbox,
  UiField,
  UiInput,
  UiNativeSelect,
  UiSelect,
  UiTextarea,
} from '@scalenderplus/ui'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import TextLink from '@/components/TextLink.vue'
import TimeZonePicker from '@/components/TimeZonePicker.vue'
import { useRemoteCalendars } from '@/composables/booking'
import { useCalendarBrands } from '@/composables/brands'
import { useCalendars } from '@/composables/calendars'
import { useDraftForm } from '@/composables/draftForm'
import { supportedLocales, type Locale } from '@/i18n'
import { disconnected, storedHere, validatePage, weekdays, type PageDraft } from '@/lib/bookingPage'
import { languageName, mainText, moveText, type Texts } from '@/lib/bookingTexts'
import { canManageCalendar } from '@/lib/calendarLevels'
import LanguageSwitch from './LanguageSwitch.vue'
import RangesEditor from './RangesEditor.vue'

/** The settings of a booking page except its form, for creating and changing it. */
const props = defineProps<{
  initial: PageDraft
  isNew: boolean
  pageId?: string
  submitLabel: string
  /** Sends the settings; thrown problems are shown in the form. */
  save: (draft: PageDraft) => Promise<void>
}>()
const { t, locale } = useI18n()

/** Members of the api's problem that are named differently here. */
const apiNames: Record<string, string> = {
  durationMinutes: 'duration',
  slotIntervalMinutes: 'interval',
  bufferBeforeMinutes: 'bufferBefore',
  bufferAfterMinutes: 'bufferAfter',
  minNoticeMinutes: 'noticeHours',
  remoteCalendarId: 'storage',
}
/** The only thing the settings can break in the form: files need appointments that are stored here. */
const noFiles = /^fields\[\d+\]\.type$/
const { draft, dirty, form, pending, formError, message, reset, submit } = useDraftForm({
  initial: () => props.initial,
  validate: validatePage,
  save: (value) => props.save(value),
  control: (member) =>
    noFiles.test(member)
      ? 'storage'
      : /[[\]]|^(fields|dateHours|translations)/.test(member)
        ? null
        : (apiNames[member] ?? member),
  apiMessage: (member, texts) =>
    member === 'slug'
      ? t('bookingPages.errors.slugTaken')
      : noFiles.test(member)
        ? t('bookingPages.storage.noFiles')
        : texts.join(' '),
  // Only the texts in the page's language are required.
  onErrors: () => (active.value = draft.value.language),
})

/** The language the texts are written in at the moment. */
const active = ref(props.initial.language)
const languages = supportedLocales.map((value) => ({ value, label: languageName(value) }))
const written = computed(() => [draft.value.title, draft.value.description, draft.value.location])
function changeLanguage(to: Locale) {
  const from = draft.value.language
  for (const member of ['title', 'description', 'location'] as const)
    draft.value[member] = moveText(draft.value[member], from, to)
  draft.value.language = active.value = to
}
const placeholder = (texts: Texts) =>
  active.value === draft.value.language ? '' : mainText(texts, draft.value.language)

const calendars = useCalendars()
const calendarOptions = computed(() =>
  (calendars.data.value ?? [])
    .filter((c) => canManageCalendar(c.myLevel) && !c.frozen)
    .map((c) => ({ value: c.id, label: c.name })),
)
const remoteCalendars = useRemoteCalendars(props.pageId)
const storageOptions = computed(() => {
  const remote = (remoteCalendars.data.value ?? []).map((c) => ({
    value: c.id,
    label: t('bookingPages.storage.remote', { calendar: c.name, account: c.account }),
  }))
  // Kept selectable, so saving other settings never changes where guests' data goes.
  const gone =
    props.initial.storage === disconnected
      ? [{ value: disconnected, label: t('bookingPages.storage.disconnected') }]
      : []
  return [{ value: storedHere, label: t('bookingPages.storage.here') }, ...gone, ...remote]
})
const storageWarning = computed(() => {
  if (draft.value.storage === disconnected) return t('bookingPages.storage.disconnectedText')
  return remoteCalendars.data.value?.find((c) => c.id === draft.value.storage)?.needsReconnect
    ? t('bookingPages.storage.reconnect')
    : null
})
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

const brands = useCalendarBrands(() => draft.value.calendarId)
const brandOptions = computed(() => {
  const { items = [], maxPagesPerBrand = null, pagesByBrand = {} } = brands.data.value ?? {}
  const current = props.initial.brandId
  const options = items
    // As many pages as own branding includes use it already.
    .filter(
      (b) =>
        b.id === current ||
        maxPagesPerBrand === null ||
        (pagesByBrand[b.id] ?? 0) < maxPagesPerBrand,
    )
    .map((b) => ({ value: b.id, label: b.name }))
  // Chosen before the calendar got another owner: kept unless changed.
  if (current && brands.data.value && !items.some((b) => b.id === current))
    options.push({ value: current, label: t('bookingPages.look.otherOwner') })
  return options
})
const allUsed = computed(
  () => (brands.data.value?.items.length ?? 0) > 0 && brandOptions.value.length === 0,
)
// Another calendar can have another owner with other brands.
watch(
  () => draft.value.calendarId,
  () => {
    if (props.isNew) draft.value.brandId = ''
  },
)

const weekday = (index: number) =>
  // 1 Nov 2027 is a Monday.
  new Intl.DateTimeFormat(locale.value, { weekday: 'long', timeZone: 'UTC' }).format(
    new Date(`2027-11-0${index + 1}T12:00:00Z`),
  )

const numbers = [
  { member: 'duration', group: 'time' },
  { member: 'interval', group: 'time' },
  { member: 'bufferBefore', group: 'buffer' },
  { member: 'bufferAfter', group: 'buffer' },
  { member: 'noticeHours', group: 'limit' },
  { member: 'maxDaysAhead', group: 'limit' },
  { member: 'maxPerDay', group: 'limit' },
] as const
const kinds = ['appointment', 'event'] as const
const isEvent = computed(() => draft.value.kind === 'event')
const registrationNumbers = ['maxAttendees', 'noticeHours', 'maxDaysAhead'] as const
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
        <fieldset v-if="isNew" class="grid gap-3 sm:grid-cols-2">
          <legend class="mb-2 text-sm font-medium">{{ t('bookingPages.kinds.legend') }}</legend>
          <label
            v-for="kind in kinds"
            :key="kind"
            class="flex cursor-pointer gap-3 rounded-xl border border-border p-4 has-checked:border-primary has-checked:bg-surface-muted has-focus-visible:outline-2 has-focus-visible:outline-offset-2 has-focus-visible:outline-focus"
          >
            <input
              v-model="draft.kind"
              type="radio"
              name="booking-page-kind"
              :value="kind"
              class="mt-1 size-4 shrink-0 accent-primary"
              :data-testid="`booking-page-kind-${kind}`"
            />
            <span class="flex flex-col gap-0.5">
              <span class="text-sm font-medium">{{ t(`bookingPages.kinds.${kind}`) }}</span>
              <span class="text-sm text-on-surface-muted">{{
                t(`bookingPages.kinds.${kind}Hint`)
              }}</span>
            </span>
          </label>
        </fieldset>
        <UiField
          v-if="isNew"
          :label="t('bookingPages.general.calendar')"
          :hint="
            t(
              isEvent
                ? 'bookingPages.registration.calendarHint'
                : 'bookingPages.general.calendarHint',
            )
          "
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
        <div
          v-if="!isEvent && (storageOptions.length > 1 || draft.storage !== storedHere)"
          class="flex flex-col gap-3"
        >
          <UiField
            :label="t('bookingPages.storage.label')"
            :hint="
              t(
                draft.storage === storedHere
                  ? 'bookingPages.storage.hereHint'
                  : 'bookingPages.storage.remoteHint',
              )
            "
            :errors="message('storage')"
          >
            <UiNativeSelect
              v-model="draft.storage"
              :options="storageOptions"
              data-testid="booking-page-storage"
            />
          </UiField>
          <UiAlert v-if="storageWarning" variant="warning" data-testid="booking-storage-warning">
            {{ storageWarning }}
          </UiAlert>
        </div>
        <p
          v-else-if="!isEvent && remoteCalendars.isSuccess.value"
          class="text-sm text-on-surface-muted"
          data-testid="booking-storage-connect"
        >
          {{ t('bookingPages.storage.connectHint', { mode: t('caldavAccounts.modes.live_only') }) }}
          <TextLink :to="{ name: 'settings-feeds' }">{{
            t('bookingPages.storage.connect')
          }}</TextLink>
        </p>
        <UiField
          :label="t('bookingPages.languages.pageLanguage')"
          :hint="t('bookingPages.languages.pageLanguageHint')"
          :errors="message('language')"
        >
          <UiNativeSelect
            :model-value="draft.language"
            :options="languages"
            data-testid="booking-page-language"
            @update:model-value="changeLanguage($event as Locale)"
          />
        </UiField>
        <LanguageSwitch
          v-model="active"
          :language="draft.language"
          :texts="written"
          testid="booking-page-texts"
        />
        <UiField
          :label="t('bookingPages.general.name')"
          :hint="isEvent ? undefined : t('bookingPages.general.nameHint')"
          :errors="message('title')"
          required
        >
          <UiInput
            v-model="draft.title[active]"
            :placeholder="placeholder(draft.title)"
            :lang="active"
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
            v-model="draft.description[active]"
            :placeholder="placeholder(draft.description)"
            :lang="active"
            maxlength="4000"
            rows="3"
            data-testid="booking-page-description"
          />
        </UiField>
        <UiField
          :label="t('bookingPages.general.location')"
          :hint="
            t(
              isEvent
                ? 'bookingPages.registration.locationHint'
                : 'bookingPages.general.locationHint',
            )
          "
          :errors="message('location')"
        >
          <UiInput
            v-model="draft.location[active]"
            :placeholder="placeholder(draft.location)"
            :lang="active"
            maxlength="500"
            autocomplete="off"
            data-testid="booking-page-location"
          />
        </UiField>
        <UiCheckbox
          v-model="draft.active"
          :label="t(isEvent ? 'bookingPages.registration.active' : 'bookingPages.general.active')"
          :description="
            t(isEvent ? 'bookingPages.registration.activeHint' : 'bookingPages.general.activeHint')
          "
          data-testid="booking-page-active"
        />
      </div>
    </SettingsCard>

    <SettingsCard
      v-if="draft.calendarId"
      :title="t('bookingPages.look.title')"
      :description="t('bookingPages.look.description')"
    >
      <div class="flex flex-col gap-3">
        <UiField :label="t('bookingPages.look.brand')" :errors="message('brandId')">
          <UiNativeSelect
            v-model="draft.brandId"
            :options="brandOptions"
            :placeholder="t('bookingPages.look.none')"
            data-testid="booking-page-brand"
          />
        </UiField>
        <p
          v-if="draft.brandId && brands.data.value && !brands.data.value.active"
          class="text-sm text-on-surface-muted"
          data-testid="booking-page-brand-inactive"
        >
          {{ t('branding.inactive') }}
        </p>
        <p v-if="allUsed" class="text-sm text-on-surface-muted">
          {{ t('bookingPages.look.allUsed') }}
        </p>
        <RouterLink
          :to="{ name: 'settings-branding' }"
          class="self-start text-sm font-medium text-primary underline underline-offset-2"
          >{{ t('branding.manage') }}</RouterLink
        >
      </div>
    </SettingsCard>

    <SettingsCard
      v-if="isEvent"
      :title="t('bookingPages.registration.title')"
      :description="t('bookingPages.registration.description')"
    >
      <div class="flex flex-col gap-6">
        <div class="grid gap-5 sm:grid-cols-2">
          <UiField
            v-for="member in registrationNumbers"
            :key="member"
            :label="t(`bookingPages.registration.${member}`)"
            :hint="t(`bookingPages.registration.${member}Hint`)"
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
        <UiCheckbox
          v-model="draft.requiresApproval"
          :label="t('bookingPages.registration.approval')"
          :description="t('bookingPages.registration.approvalHint')"
          data-testid="booking-page-approval"
        />
        <UiCheckbox
          v-model="draft.waitlist"
          :label="t('bookingPages.registration.waitlist')"
          :description="
            t(
              draft.requiresApproval
                ? 'bookingPages.registration.waitlistApprovalHint'
                : 'bookingPages.registration.waitlistHint',
            )
          "
          data-testid="booking-page-waitlist"
        />
      </div>
    </SettingsCard>

    <SettingsCard
      v-else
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
      :title="t('bookingPages.privacy.title')"
      :description="t('bookingPages.privacy.description')"
    >
      <div class="flex flex-col gap-5">
        <UiField
          :label="t('bookingPages.privacy.days')"
          :hint="
            t(
              draft.storage === storedHere
                ? 'bookingPages.privacy.daysHint'
                : 'bookingPages.storage.daysHint',
            )
          "
          :errors="message('guestDataDays')"
        >
          <UiInput
            v-model="draft.guestDataDays"
            inputmode="numeric"
            autocomplete="off"
            placeholder="90"
            data-testid="booking-page-guestDataDays"
          />
        </UiField>
        <UiField
          :label="t('bookingPages.privacy.controller')"
          :hint="t('bookingPages.privacy.controllerHint')"
          :errors="message('controller')"
        >
          <UiInput
            v-model="draft.controller"
            maxlength="300"
            autocomplete="off"
            data-testid="booking-page-controller"
          />
        </UiField>
        <UiField
          :label="t('bookingPages.privacy.url')"
          :hint="t('bookingPages.privacy.urlHint')"
          :errors="message('privacyUrl')"
        >
          <UiInput
            v-model="draft.privacyUrl"
            type="url"
            maxlength="500"
            autocomplete="off"
            data-testid="booking-page-privacyUrl"
          />
        </UiField>
        <UiCheckbox
          v-if="draft.storage === storedHere"
          v-model="draft.nameInEvent"
          :label="t(isEvent ? 'bookingPages.registration.names' : 'bookingPages.privacy.name')"
          :description="
            t(isEvent ? 'bookingPages.registration.namesHint' : 'bookingPages.privacy.nameHint')
          "
          data-testid="booking-page-name-in-event"
        />
      </div>
    </SettingsCard>

    <div class="flex flex-col gap-3">
      <FormAlert :message="formError" />
      <div class="flex justify-end gap-2">
        <UiButton v-if="!isNew" variant="ghost" :disabled="!dirty || pending" @click="reset()">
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
