<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { useQueryClient } from '@tanstack/vue-query'
import { ArrowLeft, MailWarning } from '@lucide/vue'
import { UiAlert, useToast } from '@scalenderplus/ui'
import { api } from '@/api'
import PageHeader from '@/components/PageHeader.vue'
import PageForm from '@/components/booking/PageForm.vue'
import { bookingKeys } from '@/composables/booking'
import { useCalendars } from '@/composables/calendars'
import { useEmailVerified } from '@/composables/session'
import { call } from '@/lib/apiError'
import { formRequest, newField } from '@/lib/bookingForm'
import { newPage, toRequest, type PageDraft } from '@/lib/bookingPage'
import { isLocale, makeTexts } from '@/lib/bookingTexts'
import { canManageCalendar } from '@/lib/calendarLevels'
import { browserTimeZone } from '@/lib/timeZones'

const { t, locale } = useI18n()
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
/** Waits for the calendars, so the first one is preselected. */
const initial = computed(() =>
  calendars.data.value
    ? newPage(
        usable.value[0]?.id ?? '',
        usable.value[0]?.defaultTimeZone ?? browserTimeZone(),
        isLocale(locale.value) ? locale.value : 'en',
      )
    : null,
)

/** The form starts with the email address; the form tab follows. */
const form = () => ({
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
  const body = toRequest(draft, formRequest(form(), draft.language))
  const { data } = await call(
    api.POST('/api/v1/booking-pages', { body: { ...body, calendarId: draft.calendarId } }),
  )
  await queryClient.invalidateQueries({ queryKey: bookingKeys.pages, exact: true })
  toast.success(t('bookingPages.created'))
  await router.push({ name: 'booking-form', params: { pageId: data.id } })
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
      :initial="initial"
      is-new
      :submit-label="t('bookingPages.create')"
      :save="save"
    />
  </div>
</template>
