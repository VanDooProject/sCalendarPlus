<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { CalendarPlus, KeyRound, Plus, RefreshCw, Trash2, TriangleAlert } from '@lucide/vue'
import { UiAlert, UiButton, UiDialog, UiSpinner, useToast } from '@scalenderplus/ui'
import { useBrand } from '@/config'
import { api } from '@/api'
import ConnectAccountDialog from '@/components/caldav/ConnectAccountDialog.vue'
import LinkCalendarDialog from '@/components/caldav/LinkCalendarDialog.vue'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import {
  caldavReasonKey,
  useCalDavAccounts,
  type CalDavAccount,
  type CalDavLink,
} from '@/composables/caldavAccounts'
import { useCalendars } from '@/composables/calendars'
import { useFeedLabels } from '@/composables/feeds'
import { useEmailVerified } from '@/composables/session'
import { ApiError, call } from '@/lib/apiError'
import { errorMessage } from '@/lib/errorMessages'

/** Accounts on other calendar servers (Zoho, iCloud, …) and the calendars synced with them. */
const { t } = useI18n()
const toast = useToast()
const app = useBrand().name
const verified = useEmailVerified()
const calendars = useCalendars()
const { formatDateTime } = useFeedLabels()
const { query, refresh, expectSync } = useCalDavAccounts()
const accounts = computed(() => query.data.value ?? [])
const linkedCalendarIds = computed(() =>
  accounts.value.flatMap((a) => a.links.flatMap((l) => (l.calendarId ? [l.calendarId] : []))),
)

function target(link: CalDavLink): string {
  const mode = t(`caldavAccounts.modes.${link.mode as 'two_way' | 'pull_only' | 'live_only'}`)
  const name = calendars.data.value?.find((c) => c.id === link.calendarId)?.name
  return name ? t('caldavAccounts.syncedWith', { name, mode }) : mode
}

function status(account: CalDavAccount, link: CalDavLink): string | null {
  if (link.mode === 'live_only') return null
  if (account.needsReconnect) return t('caldavAccounts.status.stopped')
  if (link.lastError)
    return t('caldavAccounts.status.problem', { reason: t(caldavReasonKey(link.lastError)) })
  return link.lastSuccessAt
    ? t('caldavAccounts.status.synced', { when: formatDateTime(link.lastSuccessAt) })
    : t('caldavAccounts.status.waiting')
}

const connectOpen = ref(false)
const reconnecting = ref<CalDavAccount | null>(null)
function openConnect(account: CalDavAccount | null) {
  reconnecting.value = account
  connectOpen.value = true
}

const linkOpen = ref(false)
const linkingId = ref<string | null>(null)
const linking = computed(() => accounts.value.find((a) => a.id === linkingId.value))
function openLink(account: CalDavAccount) {
  linkingId.value = account.id
  linkOpen.value = true
}

async function saved(account: CalDavAccount) {
  const wasNew = !reconnecting.value
  await expectSync()
  if (wasNew) openLink(account)
  else toast.success(t('caldavAccounts.password.done', { name: account.name }))
}

async function linked(name: string, live: boolean) {
  await (live ? refresh() : expectSync())
  toast.success(t(live ? 'caldavAccounts.link.doneLive' : 'caldavAccounts.link.done', { name }))
}

async function sync(link: CalDavLink) {
  try {
    await call(api.POST('/api/v1/caldav-links/{id}/sync', { params: { path: { id: link.id } } }))
    toast.success(t('caldavAccounts.sync.started', { name: link.name }))
    await expectSync()
  } catch (error) {
    toast.show({ variant: 'error', title: errorMessage(t, error) })
  }
}

type Pending =
  | { kind: 'disconnect' | 'unlink' | 'unlinkLive'; name: string; id: string; pages: number }
  | { kind: 'deletions'; name: string; id: string; count: number }
const pending = ref<Pending | null>(null)
/** Booking pages that offer no times after the confirmation. */
const affectedPages = computed(() =>
  pending.value && 'pages' in pending.value ? pending.value.pages : 0,
)
const pageCount = (account: CalDavAccount) =>
  account.links.reduce((sum, l) => sum + l.bookingPageCount, 0)
const confirmOpen = ref(false)
const confirmError = ref<string | null>(null)
const busy = ref(false)
function ask(next: Pending) {
  pending.value = next
  confirmError.value = null
  confirmOpen.value = true
}

async function confirm() {
  const p = pending.value
  if (!p) return
  const params = { path: { id: p.id } }
  busy.value = true
  confirmError.value = null
  try {
    if (p.kind === 'deletions') {
      await call(
        api.POST('/api/v1/caldav-links/{id}/sync', {
          params: { ...params, query: { confirmDeletions: true } },
        }),
      )
      await expectSync()
    } else {
      try {
        await (p.kind === 'disconnect'
          ? call(api.DELETE('/api/v1/caldav-connections/{id}', { params }))
          : call(api.DELETE('/api/v1/caldav-links/{id}', { params })))
      } catch (error) {
        // Already gone (another tab): the goal is reached.
        if (!(error instanceof ApiError && error.status === 404)) throw error
      }
      await refresh()
    }
    confirmOpen.value = false
    toast.success(t(`caldavAccounts.${p.kind}.done`, { name: p.name }))
  } catch (error) {
    confirmError.value = errorMessage(t, error)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <SettingsCard
    :title="t('caldavAccounts.title')"
    :description="t('caldavAccounts.description', { app })"
    data-testid="caldav-accounts"
  >
    <div v-if="query.isPending.value" class="flex justify-center py-6">
      <UiSpinner class="size-6 text-primary" :label="t('common.loading')" />
    </div>
    <div v-else-if="query.isError.value" class="flex flex-col items-start gap-2">
      <FormAlert :message="errorMessage(t, query.error.value)" />
      <UiButton variant="secondary" size="sm" @click="query.refetch()">
        {{ t('common.retry') }}
      </UiButton>
    </div>
    <p
      v-else-if="accounts.length === 0"
      class="text-sm text-on-surface-muted"
      data-testid="caldav-accounts-empty"
    >
      {{ verified ? t('caldavAccounts.empty') : t('caldavAccounts.verifyFirst') }}
    </p>
    <ul v-else class="flex flex-col divide-y divide-border">
      <li
        v-for="account in accounts"
        :key="account.id"
        class="flex flex-col gap-3 py-4 first:pt-0 last:pb-0"
        :data-testid="`caldav-account-${account.id}`"
      >
        <div class="flex flex-wrap items-start gap-3">
          <div class="flex min-w-0 flex-1 flex-col gap-1 text-sm">
            <h3 class="font-medium break-words">{{ account.name }}</h3>
            <p class="break-words text-on-surface-muted">{{ account.username }}</p>
          </div>
          <div class="flex flex-wrap gap-2">
            <UiButton
              v-if="verified && !account.needsReconnect"
              variant="secondary"
              size="sm"
              :aria-label="t('caldavAccounts.link.actionFor', { name: account.name })"
              :data-testid="`caldav-link-${account.id}`"
              @click="openLink(account)"
            >
              <CalendarPlus class="size-4" aria-hidden="true" />{{
                t('caldavAccounts.link.action')
              }}
            </UiButton>
            <UiButton
              variant="ghost"
              size="sm"
              class="text-on-danger-soft"
              :aria-label="t('caldavAccounts.disconnect.actionFor', { name: account.name })"
              :data-testid="`caldav-disconnect-${account.id}`"
              @click="
                ask({
                  kind: 'disconnect',
                  id: account.id,
                  name: account.name,
                  pages: pageCount(account),
                })
              "
            >
              <Trash2 class="size-4" aria-hidden="true" />{{
                t('caldavAccounts.disconnect.action')
              }}
            </UiButton>
          </div>
        </div>
        <UiAlert v-if="account.needsReconnect" variant="warning" role="status">
          <template #icon><TriangleAlert aria-hidden="true" /></template>
          <div class="flex flex-col items-start gap-2">
            <p>{{ t('caldavAccounts.password.needed') }}</p>
            <UiButton
              size="sm"
              :data-testid="`caldav-reconnect-${account.id}`"
              @click="openConnect(account)"
            >
              <KeyRound class="size-4" aria-hidden="true" />{{
                t('caldavAccounts.password.action')
              }}
            </UiButton>
          </div>
        </UiAlert>
        <ul v-if="account.links.length > 0" class="flex flex-col gap-3">
          <li
            v-for="link in account.links"
            :key="link.id"
            class="flex flex-wrap items-start gap-3 rounded-lg border border-border px-4 py-3"
            :data-testid="`caldav-linked-${link.id}`"
          >
            <div class="flex min-w-0 flex-1 flex-col gap-1 text-sm">
              <p class="font-medium break-words">{{ link.name }}</p>
              <p class="break-words text-on-surface-muted">{{ target(link) }}</p>
              <p v-if="status(account, link)" class="text-on-surface-muted">
                {{ status(account, link) }}
              </p>
              <p v-if="link.skippedCount > 0" class="text-on-surface-muted">
                {{ t('caldavAccounts.skipped', link.skippedCount) }}
              </p>
              <UiButton
                v-if="link.pendingDeletions > 0"
                class="self-start"
                variant="secondary"
                size="sm"
                :data-testid="`caldav-deletions-${link.id}`"
                @click="
                  ask({
                    kind: 'deletions',
                    id: link.id,
                    name: link.name,
                    count: link.pendingDeletions,
                  })
                "
              >
                {{ t('caldavAccounts.deletions.action') }}
              </UiButton>
            </div>
            <div class="flex flex-wrap gap-2">
              <UiButton
                v-if="verified && link.mode !== 'live_only' && !account.needsReconnect"
                variant="secondary"
                size="sm"
                :aria-label="t('caldavAccounts.sync.actionFor', { name: link.name })"
                :data-testid="`caldav-sync-${link.id}`"
                @click="sync(link)"
              >
                <RefreshCw class="size-4" aria-hidden="true" />{{ t('caldavAccounts.sync.action') }}
              </UiButton>
              <UiButton
                variant="ghost"
                size="sm"
                class="text-on-danger-soft"
                :aria-label="t('caldavAccounts.unlink.actionFor', { name: link.name })"
                :data-testid="`caldav-unlink-${link.id}`"
                @click="
                  ask({
                    kind: link.mode === 'live_only' ? 'unlinkLive' : 'unlink',
                    id: link.id,
                    name: link.name,
                    pages: link.bookingPageCount,
                  })
                "
              >
                <Trash2 class="size-4" aria-hidden="true" />{{ t('caldavAccounts.unlink.action') }}
              </UiButton>
            </div>
          </li>
        </ul>
        <p v-else class="text-sm text-on-surface-muted">{{ t('caldavAccounts.noLinks') }}</p>
      </li>
    </ul>
    <template v-if="verified" #footer>
      <UiButton data-testid="caldav-connect" @click="openConnect(null)">
        <Plus class="size-4" aria-hidden="true" />{{ t('caldavAccounts.connect.action') }}
      </UiButton>
    </template>
  </SettingsCard>

  <ConnectAccountDialog v-model:open="connectOpen" :account="reconnecting" @saved="saved" />
  <LinkCalendarDialog
    v-if="linking"
    :key="linking.id"
    v-model:open="linkOpen"
    :account="linking"
    :linked-calendar-ids="linkedCalendarIds"
    @linked="linked"
  />
  <UiDialog
    v-model:open="confirmOpen"
    :title="pending ? t(`caldavAccounts.${pending.kind}.title`, { name: pending.name }) : ''"
    :description="
      pending
        ? t(`caldavAccounts.${pending.kind}.text`, {
            count: 'count' in pending ? pending.count : 0,
            app,
          })
        : ''
    "
    :close-label="t('common.close')"
    testid="caldav-confirm-dialog"
  >
    <FormAlert :message="confirmError" />
    <UiAlert v-if="affectedPages > 0" variant="warning" data-testid="caldav-confirm-pages">
      <template #icon><TriangleAlert aria-hidden="true" /></template>
      {{ t('caldavAccounts.bookingPages', affectedPages) }}
    </UiAlert>
    <template #footer>
      <UiButton variant="ghost" @click="confirmOpen = false">{{ t('common.cancel') }}</UiButton>
      <UiButton
        variant="danger"
        :loading="busy"
        data-testid="caldav-confirm-submit"
        @click="confirm"
      >
        {{ pending ? t(`caldavAccounts.${pending.kind}.confirm`) : '' }}
      </UiButton>
    </template>
  </UiDialog>
</template>
