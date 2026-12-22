<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { useQueryClient } from '@tanstack/vue-query'
import { ArrowLeft, MailWarning } from '@lucide/vue'
import { UiAlert, useToast } from '@scalenderplus/ui'
import { api } from '@/api'
import PageHeader from '@/components/PageHeader.vue'
import PageForm from '@/components/booking/PageForm.vue'
import { bookingKeys, useBookingPage } from '@/composables/booking'
import { useCalendars } from '@/composables/calendars'
import { useEmailVerified } from '@/composables/session'
import { call } from '@/lib/apiError'
import { formFromResponse, formRequest, newField } from '@/lib/bookingForm'
import { fromResponse, newPage, toRequest, type PageDraft } from '@/lib/bookingPage'
import { isLocale, makeTexts } from '@/lib/bookingTexts'
import { canManageCalendar } from '@/lib/calendarLevels'
import { browserTimeZone } from '@/lib/timeZones'

const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const toast = useToast()
const queryClient = useQueryClient()
const verified = useEmailVerified()
const calendars = useCalendars()

/** `de-AT` → AT; empty when the browser's language names no region. */
function browserCountry(): string {
  try {
    return new Intl.Locale(navigator.language).region ?? ''
  } catch {
    return ''
  }
}

const usable = computed(() =>
  (calendars.data.value ?? []).filter((c) => canManageCalendar(c.myLevel) && !c.frozen),
)
/** `?copy={id}`: starts with the settings and the form of another page. */
const copyId = computed(() => (typeof route.query.copy === 'string' ? route.query.copy : ''))
const copied = useBookingPage(copyId)
const source = computed(() => (copyId.value ? copied.data.value?.page : undefined))
/** Waits for the calendars, so the first one is preselected, and for the page to copy. */
const initial = computed(() => {
  if (!calendars.data.value || (copyId.value && copied.isPending.value)) return null
  if (source.value) return { ...fromResponse(source.value), slug: '', dates: [] }
  return newPage(
    usable.value[0]?.id ?? '',
    usable.value[0]?.defaultTimeZone ?? browserTimeZone(),
    isLocale(locale.value) ? locale.value : 'en',
  )
})

/** The form starts with the email address; the form tab follows. */
const newForm = () => ({
  fields: [
    newField(
      'email',
      makeTexts((l) => t('bookingPages.fields.types.email', {}, { locale: l })),
      true,
    ),
  ],
  defaultCountry: browserCountry(),
  detailsInEvent: false,
})

async function save(draft: PageDraft) {
  const form = source.value ? formFromResponse(source.value) : newForm()
  const body = toRequest(draft, formRequest(form, draft.language))
  const { data } = await call(
    api.POST('/api/v1/booking-pages', {
      body: { ...body, kind: draft.kind, calendarId: draft.calendarId },
    }),
  )
  await queryClient.invalidateQueries({ queryKey: bookingKeys.pages, exact: true })
  toast.success(t('bookingPages.created'))
  // A copied form is ready: next come the dates.
  const next = source.value && draft.kind === 'event' ? 'booking-dates' : 'booking-form'
  await router.push({ name: next, params: { pageId: data.id } })
}
</script>

<template>
  <div class="mx-auto flex max-w-4xl flex-col gap-6">
    <RouterLink
      :to="{ name: 'booking' }"
      class="inline-flex w-fit items-center gap-1.5 rounded-md text-sm font-medium text-on-surface-muted hover:text-on-surface focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-focus"
    >
      <ArrowLeft class="size-4" aria-hidden="true" />{{ t('bookingPages.back') }}
    </RouterLink>
    <PageHeader :title="t('bookingPages.new')" />
    <UiAlert v-if="!verified" variant="warning">
      <template #icon><MailWarning aria-hidden="true" /></template>
      {{ t('bookingPages.verifyFirst') }}
    </UiAlert>
    <PageForm
      v-if="initial"
      :key="copyId"
      :initial="initial"
      is-new
      :submit-label="t('bookingPages.create')"
      :save="save"
    />
  </div>
</template>
