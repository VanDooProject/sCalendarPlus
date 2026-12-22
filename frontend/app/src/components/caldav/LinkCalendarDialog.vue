<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQueryClient } from '@tanstack/vue-query'
import {
  UiAlert,
  UiButton,
  UiCheckbox,
  UiDialog,
  UiField,
  UiSelect,
  UiSpinner,
} from '@scalenderplus/ui'
import { useBrand } from '@/config'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import {
  caldavReasonKey,
  type CalDavAccount,
  type RemoteCalendar,
} from '@/composables/caldavAccounts'
import { calendarsQueryKey, useCalendars } from '@/composables/calendars'
import { useSession } from '@/composables/session'
import { call } from '@/lib/apiError'
import { calendarErrorMessage } from '@/lib/calendarLevels'
import { errorMessage, isApiError } from '@/lib/errorMessages'

/** Picks a calendar of a connected account, and the calendar here that it is synced with or live access for booking pages. */
const props = defineProps<{ account: CalDavAccount; linkedCalendarIds: readonly string[] }>()
const open = defineModel<boolean>('open', { required: true })
const emit = defineEmits<{ linked: [name: string, live: boolean] }>()

const newCalendar = 'new'
const { t } = useI18n()
const app = useBrand().name
const queryClient = useQueryClient()
const calendars = useCalendars()
const { user } = useSession()

const remote = ref<RemoteCalendar[] | null>(null)
const url = ref<string>()
const target = ref<string>(newCalendar)
const mode = ref<'two_way' | 'pull_only' | 'live_only'>('two_way')
const live = computed(() => mode.value === 'live_only')
const sendRestricted = ref(false)
const busy = ref(false)
const error = ref<string | null>(null)

const free = computed(() =>
  (remote.value ?? []).filter((c) => !props.account.links.some((l) => l.url === c.url)),
)
const chosen = computed(() => free.value.find((c) => c.url === url.value))
const remoteOptions = computed(() => free.value.map((c) => ({ value: c.url, label: c.name })))
const targetOptions = computed(() => [
  {
    value: newCalendar,
    label: t('caldavAccounts.link.newCalendar', { name: chosen.value?.name ?? '' }),
  },
  ...(calendars.data.value ?? [])
    .filter(
      (c) =>
        ['manage', 'owner'].includes(c.myLevel) &&
        !c.frozen &&
        !props.linkedCalendarIds.includes(c.id),
    )
    .map((c) => ({ value: c.id, label: c.name })),
])
const modeOptions = computed(() =>
  (chosen.value?.readOnly
    ? (['pull_only'] as const)
    : (['two_way', 'pull_only', 'live_only'] as const)
  ).map((value) => ({ value, label: t(`caldavAccounts.modes.${value}`) })),
)
const modeHint = computed(() => {
  if (chosen.value?.readOnly) return t('caldavAccounts.link.readOnly')
  return live.value ? t('caldavAccounts.link.liveHint', { app }) : undefined
})
watch(chosen, (c) => {
  if (c?.readOnly) mode.value = 'pull_only'
})

function message(e: unknown): string {
  if (isApiError(e, 'caldav_failed'))
    return t('caldavAccounts.errors.failed', {
      reason: t(caldavReasonKey((e.problem as { reason?: unknown }).reason)),
    })
  if (isApiError(e, 'conflict')) return t('caldavAccounts.errors.linked')
  return errorMessage(t, e)
}

async function load() {
  remote.value = null
  error.value = null
  try {
    const { data } = await call(
      api.GET('/api/v1/caldav-connections/{id}/calendars', {
        params: { path: { id: props.account.id } },
      }),
    )
    remote.value = data.items
    url.value = free.value[0]?.url
  } catch (e) {
    error.value = message(e)
  }
}
watch(
  open,
  (now) => {
    if (!now) return
    target.value = newCalendar
    mode.value = 'two_way'
    sendRestricted.value = false
    void load()
  },
  { immediate: true },
)

async function submit() {
  const calendar = chosen.value
  if (!calendar) return
  busy.value = true
  error.value = null
  try {
    if (!live.value && target.value === newCalendar) {
      try {
        const { data } = await call(
          api.POST('/api/v1/calendars', {
            body: {
              name: calendar.name.slice(0, 100),
              defaultTimeZone: user.value?.timeZone ?? 'UTC',
            },
          }),
        )
        await queryClient.invalidateQueries({ queryKey: calendarsQueryKey })
        target.value = data.id // a second try after an error uses it instead of creating another one
      } catch (e) {
        error.value = calendarErrorMessage(t, e)
        return
      }
    }
    await call(
      api.POST('/api/v1/caldav-connections/{id}/links', {
        params: { path: { id: props.account.id } },
        body: {
          url: calendar.url,
          mode: mode.value,
          calendarId: live.value ? null : target.value,
          sendRestricted: mode.value === 'two_way' && sendRestricted.value,
        },
      }),
    )
    open.value = false
    emit('linked', calendar.name, live.value)
  } catch (e) {
    error.value = isApiError(e, 'plan_limit_reached') ? t('caldavAccounts.errors.plan') : message(e)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <UiDialog
    v-model:open="open"
    :title="t('caldavAccounts.link.title', { name: account.name })"
    :description="t('caldavAccounts.link.description', { app })"
    :close-label="t('common.close')"
    testid="caldav-link-dialog"
  >
    <div v-if="!remote && !error" class="flex justify-center py-6">
      <UiSpinner class="size-6 text-primary" :label="t('caldavAccounts.link.loading')" />
    </div>
    <form
      v-else
      id="caldav-link-form"
      data-testid="caldav-link-form"
      class="flex flex-col gap-5"
      novalidate
      @submit.prevent="submit"
    >
      <FormAlert :message="error" />
      <p v-if="remote && free.length === 0" class="text-sm" data-testid="caldav-link-none">
        {{ t('caldavAccounts.link.none') }}
      </p>
      <template v-else-if="remote">
        <UiField
          :label="t('caldavAccounts.link.remote')"
          :hint="t('caldavAccounts.link.remoteHint')"
        >
          <UiSelect v-model="url" :options="remoteOptions" testid="caldav-link-remote" />
        </UiField>
        <UiField :label="t('caldavAccounts.link.mode')" :hint="modeHint">
          <UiSelect v-model="mode" :options="modeOptions" testid="caldav-link-mode" />
        </UiField>
        <UiField v-if="!live" :label="t('caldavAccounts.link.target', { app })">
          <UiSelect v-model="target" :options="targetOptions" testid="caldav-link-target" />
        </UiField>
        <template v-if="mode === 'two_way'">
          <UiCheckbox
            v-model="sendRestricted"
            :label="t('caldavAccounts.link.restricted')"
            :description="t('caldavAccounts.link.restrictedHint', { account: account.name })"
          />
          <UiAlert variant="info">{{
            t('caldavAccounts.link.visibility', { app, account: account.name })
          }}</UiAlert>
        </template>
      </template>
    </form>
    <template #footer>
      <UiButton variant="ghost" @click="open = false">{{ t('common.cancel') }}</UiButton>
      <UiButton v-if="!remote && error" data-testid="caldav-link-retry" @click="load">
        {{ t('common.retry') }}
      </UiButton>
      <UiButton
        v-else
        type="submit"
        form="caldav-link-form"
        :loading="busy"
        :disabled="!chosen"
        data-testid="caldav-link-submit"
      >
        {{ t(live ? 'caldavAccounts.link.submitLive' : 'caldavAccounts.link.submit') }}
      </UiButton>
    </template>
  </UiDialog>
</template>
