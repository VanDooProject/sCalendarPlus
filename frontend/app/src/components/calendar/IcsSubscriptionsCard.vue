<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQueryClient } from '@tanstack/vue-query'
import { Pause, Pencil, Play, Plus, RefreshCw, Rss, Trash2 } from '@lucide/vue'
import type { IcsUploadResponse } from '@scalenderplus/api-client'
import {
  UiAlert,
  UiButton,
  UiCheckbox,
  UiDialog,
  UiField,
  UiInput,
  UiSelect,
  useToast,
} from '@scalenderplus/ui'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import { useFeedLabels } from '@/composables/feeds'
import { offerUpgrade } from '@/composables/paywall'
import { useEmailVerified } from '@/composables/session'
import {
  subscriptionIntervals,
  subscriptionReasonKey,
  useSubscriptions,
  type IcsSubscription,
} from '@/composables/subscriptions'
import { ApiError, call } from '@/lib/apiError'
import { calendarErrorMessage } from '@/lib/calendarLevels'
import { errorMessage, isApiError } from '@/lib/errorMessages'

/**
 * Subscriptions of a calendar to external `.ics` addresses (`manage`, api.md "ICS subscriptions"): check an
 * address, subscribe, and see how the updates go. The address is never shown again.
 */
const props = defineProps<{ calendarId: string; frozen: boolean }>()

const { t } = useI18n()
const toast = useToast()
const queryClient = useQueryClient()
const { formatDateTime } = useFeedLabels()
const verified = useEmailVerified()
const { query, refresh, expectUpdate } = useSubscriptions(() => props.calendarId)
const items = computed(() => query.data.value?.items ?? [])

function errorText(error: unknown): string {
  if (isApiError(error, 'ics_fetch_failed')) {
    const reason = (error.problem as { reason?: unknown }).reason
    return t('icsSubscriptions.errors.fetch', { reason: t(subscriptionReasonKey(reason)) })
  }
  if (isApiError(error, 'ics_invalid')) return t('icsSubscriptions.errors.notIcs')
  if (isApiError(error, 'validation_failed')) return t('icsSubscriptions.errors.address')
  if (isApiError(error, 'plan_limit_reached')) return t('icsSubscriptions.errors.limit')
  if (isApiError(error, 'conflict')) return errorMessage(t, error)
  return calendarErrorMessage(t, error)
}

function intervalLabel(minutes: number): string {
  if (minutes % 1440 === 0) return t('icsSubscriptions.interval.days', minutes / 1440)
  if (minutes % 60 === 0) return t('icsSubscriptions.interval.hours', minutes / 60)
  return t('icsSubscriptions.interval.minutes', minutes)
}

function statusText(item: IcsSubscription): string {
  if (item.lastError) {
    const failed = t('icsSubscriptions.status.failed', {
      reason: t(subscriptionReasonKey(item.lastError)),
    })
    return item.enabled ? failed : `${t('icsSubscriptions.status.paused')} · ${failed}`
  }
  if (!item.enabled) return t('icsSubscriptions.status.paused')
  return item.lastSuccessAt
    ? t('icsSubscriptions.status.updated', { when: formatDateTime(item.lastSuccessAt) })
    : t('icsSubscriptions.status.waiting')
}

// Subscribing and editing share the dialog; `editing` is the subscription being edited.
const formOpen = ref(false)
const editing = ref<IcsSubscription | null>(null)
const url = ref('')
const name = ref('')
const interval = ref('60')
const preview = ref<IcsUploadResponse | null>(null)
const formError = ref<string | null>(null)
const busy = ref(false)
watch(url, () => (preview.value = null)) // another address must be checked again

const privateEvents = computed(
  () => preview.value?.warnings.find((w) => w.code === 'private_event')?.count ?? 0,
)
const previewText = computed(() => {
  const counts = preview.value?.counts
  if (!counts) return ''
  const others = (['duplicates', 'skipped'] as const).filter((key) => counts[key] > 0)
  return (['created', ...others] as const)
    .map((key) => t(`icsImport.counts.${key}`, counts[key]))
    .join(', ')
})
const intervalOptions = computed(() => {
  const minimum = query.data.value?.minIntervalMinutes ?? 0
  const offered = subscriptionIntervals.filter((m) => m >= minimum) as number[]
  const current = editing.value?.intervalMinutes
  return [...new Set(current ? [...offered, current] : offered)]
    .sort((a, b) => a - b)
    .map((m) => ({ value: String(m), label: intervalLabel(m) }))
})

function openForm(item: IcsSubscription | null) {
  editing.value = item
  url.value = ''
  name.value = item?.name ?? ''
  preview.value = null
  formError.value = null
  const wanted = item?.intervalMinutes ?? 60
  interval.value = String(
    item ? wanted : Math.max(wanted, query.data.value?.minIntervalMinutes ?? 0),
  )
  formOpen.value = true
}

async function submit() {
  busy.value = true
  formError.value = null
  try {
    if (editing.value) {
      const changed = Number(interval.value) !== editing.value.intervalMinutes
      await patch(editing.value.id, {
        name: name.value.trim() || editing.value.name,
        ...(changed ? { intervalMinutes: Number(interval.value) } : {}),
      })
      await refresh()
      toast.success(t('icsSubscriptions.edit.done'))
    } else if (!preview.value) {
      const checked = url.value
      const { data } = await call(
        api.POST('/api/v1/calendars/{id}/ics-subscriptions/preview', {
          params: { path: { id: props.calendarId } },
          body: { url: checked },
        }),
      )
      if (url.value === checked) preview.value = data
      return
    } else {
      await call(
        api.POST('/api/v1/calendars/{id}/ics-subscriptions', {
          params: { path: { id: props.calendarId } },
          body: {
            url: url.value,
            intervalMinutes: Number(interval.value),
            ...(name.value.trim() ? { name: name.value.trim() } : {}),
          },
        }),
      )
      await expectUpdate()
      toast.success(t('icsSubscriptions.add.done'))
    }
    formOpen.value = false
  } catch (error) {
    formError.value =
      !editing.value && isApiError(error, 'conflict')
        ? t('icsSubscriptions.errors.exists')
        : errorText(error)
    offerUpgrade(error)
  } finally {
    busy.value = false
  }
}

const patch = (id: string, body: { name?: string; intervalMinutes?: number; enabled?: boolean }) =>
  call(api.PATCH('/api/v1/ics-subscriptions/{id}', { params: { path: { id } }, body }))

// Actions of the list.
const acting = ref<string | null>(null)
const listError = ref<string | null>(null)

async function act(item: IcsSubscription, action: () => Promise<unknown>) {
  acting.value = item.id
  listError.value = null
  try {
    await action()
  } catch (error) {
    listError.value = errorText(error)
    await refresh()
  } finally {
    acting.value = null
  }
}

const syncNow = (item: IcsSubscription) =>
  act(item, async () => {
    await call(
      api.POST('/api/v1/ics-subscriptions/{id}/sync', { params: { path: { id: item.id } } }),
    )
    await expectUpdate()
    toast.success(t('icsSubscriptions.syncStarted', { name: item.name }))
  })

const toggle = (item: IcsSubscription) =>
  act(item, async () => {
    await patch(item.id, { enabled: !item.enabled })
    await (item.enabled ? refresh() : expectUpdate())
  })

// Removing.
const removeTarget = ref<IcsSubscription | null>(null)
const removeOpen = ref(false)
const keepEvents = ref(false)
const removeError = ref<string | null>(null)
const removing = ref(false)

function askRemove(item: IcsSubscription) {
  removeTarget.value = item
  keepEvents.value = false
  removeError.value = null
  removeOpen.value = true
}

async function remove() {
  const item = removeTarget.value
  if (!item) return
  removing.value = true
  removeError.value = null
  try {
    try {
      await call(
        api.DELETE('/api/v1/ics-subscriptions/{id}', {
          params: { path: { id: item.id }, query: { keepEvents: keepEvents.value } },
        }),
      )
    } catch (error) {
      if (!(error instanceof ApiError && error.status === 404)) throw error
    }
    await refresh()
    void queryClient.invalidateQueries({ queryKey: ['events'] })
    removeOpen.value = false
    toast.success(t('icsSubscriptions.remove.done', { name: item.name }))
  } catch (error) {
    removeError.value = errorText(error)
  } finally {
    removing.value = false
  }
}
</script>

<template>
  <SettingsCard
    :title="t('icsSubscriptions.title')"
    :description="t('icsSubscriptions.description')"
  >
    <div class="flex flex-col gap-4" data-testid="ics-subscriptions">
      <UiAlert v-if="!verified" variant="warning" data-testid="ics-subscriptions-verify">
        {{ t('icsSubscriptions.verifyFirst') }}
      </UiAlert>
      <FormAlert v-if="listError" :message="listError" />
      <p v-if="query.isPending.value" class="text-sm text-on-surface-muted">
        {{ t('common.loading') }}
      </p>
      <FormAlert v-else-if="query.isError.value" :message="errorText(query.error.value)" />
      <p
        v-else-if="items.length === 0"
        class="text-sm text-on-surface-muted"
        data-testid="ics-subscriptions-empty"
      >
        {{ t('icsSubscriptions.empty') }}
      </p>
      <template v-else>
        <ul class="flex flex-col divide-y divide-border">
          <li
            v-for="item in items"
            :key="item.id"
            class="flex flex-col gap-2 py-3"
            :data-testid="`ics-subscription-${item.id}`"
          >
            <div class="flex min-w-0 items-start gap-2 text-sm">
              <Rss class="mt-0.5 size-4 shrink-0 text-on-surface-muted" aria-hidden="true" />
              <div class="flex min-w-0 flex-col gap-0.5">
                <span class="font-medium break-words">{{ item.name }}</span>
                <span class="break-words text-on-surface-muted">
                  {{ item.host }} · {{ intervalLabel(item.intervalMinutes) }} ·
                  {{ t('icsSubscriptions.events', item.eventCount) }}
                </span>
                <span
                  :class="item.lastError ? 'text-on-danger-soft' : 'text-on-surface-muted'"
                  :data-testid="`ics-subscription-status-${item.id}`"
                >
                  {{ statusText(item) }}
                </span>
              </div>
            </div>
            <div class="flex flex-wrap gap-1 pl-4">
              <UiButton
                v-if="item.enabled"
                variant="ghost"
                size="sm"
                :disabled="frozen || !verified || acting === item.id"
                :aria-label="t('icsSubscriptions.actions.syncFor', { name: item.name })"
                :data-testid="`ics-subscription-sync-${item.id}`"
                @click="syncNow(item)"
              >
                <RefreshCw class="size-4" aria-hidden="true" />{{
                  t('icsSubscriptions.actions.sync')
                }}
              </UiButton>
              <UiButton
                variant="ghost"
                size="sm"
                :disabled="(frozen && !item.enabled) || !verified || acting === item.id"
                :aria-label="
                  t(`icsSubscriptions.actions.${item.enabled ? 'pauseFor' : 'resumeFor'}`, {
                    name: item.name,
                  })
                "
                :data-testid="`ics-subscription-toggle-${item.id}`"
                @click="toggle(item)"
              >
                <component :is="item.enabled ? Pause : Play" class="size-4" aria-hidden="true" />{{
                  t(`icsSubscriptions.actions.${item.enabled ? 'pause' : 'resume'}`)
                }}
              </UiButton>
              <UiButton
                variant="ghost"
                size="sm"
                :disabled="!verified"
                :aria-label="t('icsSubscriptions.actions.editFor', { name: item.name })"
                :data-testid="`ics-subscription-edit-${item.id}`"
                @click="openForm(item)"
              >
                <Pencil class="size-4" aria-hidden="true" />{{ t('icsSubscriptions.actions.edit') }}
              </UiButton>
              <UiButton
                variant="ghost"
                size="sm"
                class="text-on-danger-soft"
                :aria-label="t('icsSubscriptions.actions.removeFor', { name: item.name })"
                :data-testid="`ics-subscription-remove-${item.id}`"
                @click="askRemove(item)"
              >
                <Trash2 class="size-4" aria-hidden="true" />{{
                  t('icsSubscriptions.actions.remove')
                }}
              </UiButton>
            </div>
          </li>
        </ul>
        <p class="text-sm text-on-surface-muted">{{ t('icsSubscriptions.editing') }}</p>
      </template>
    </div>
    <template #footer>
      <p v-if="frozen" class="mr-auto text-sm text-on-surface-muted">
        {{ t('icsSubscriptions.frozenHint') }}
      </p>
      <UiButton
        variant="secondary"
        :disabled="frozen || !verified || !query.data.value"
        data-testid="ics-subscription-add"
        @click="openForm(null)"
      >
        <Plus class="size-4" aria-hidden="true" />{{ t('icsSubscriptions.actions.add') }}
      </UiButton>
    </template>
  </SettingsCard>

  <UiDialog
    v-model:open="formOpen"
    :title="
      editing
        ? t('icsSubscriptions.edit.title', { name: editing.name })
        : t('icsSubscriptions.add.title')
    "
    :description="editing ? undefined : t('icsSubscriptions.add.description')"
    :close-label="t('common.close')"
    size="lg"
    testid="ics-subscription-dialog"
  >
    <form
      id="ics-subscription-form"
      class="flex flex-col gap-5"
      novalidate
      @submit.prevent="submit"
    >
      <FormAlert :message="formError" />
      <UiField
        v-if="!editing"
        :label="t('icsSubscriptions.add.url')"
        :hint="t('icsSubscriptions.add.urlHint')"
      >
        <UiInput
          v-model="url"
          inputmode="url"
          maxlength="2000"
          autocomplete="off"
          autocapitalize="off"
          spellcheck="false"
          data-testid="ics-subscription-url"
        />
      </UiField>
      <template v-if="editing || preview">
        <UiAlert v-if="preview" data-testid="ics-subscription-preview">
          {{ t('icsSubscriptions.add.found') }}
          {{ previewText }}
        </UiAlert>
        <UiAlert v-if="privateEvents" variant="warning" data-testid="ics-subscription-private">
          {{ t('icsSubscriptions.add.private', privateEvents) }}
        </UiAlert>
        <div class="grid gap-5 sm:grid-cols-2">
          <UiField
            :label="t('icsSubscriptions.add.name')"
            :hint="editing ? undefined : t('icsSubscriptions.add.nameHint')"
          >
            <UiInput
              v-model="name"
              maxlength="100"
              autocomplete="off"
              data-testid="ics-subscription-name"
            />
          </UiField>
          <UiField :label="t('icsSubscriptions.interval.label')">
            <UiSelect
              v-model="interval"
              :options="intervalOptions"
              testid="ics-subscription-interval"
            />
          </UiField>
        </div>
      </template>
    </form>
    <template #footer>
      <UiButton variant="ghost" @click="formOpen = false">{{ t('common.cancel') }}</UiButton>
      <UiButton
        type="submit"
        form="ics-subscription-form"
        :disabled="!editing && !url.trim()"
        :loading="busy"
        data-testid="ics-subscription-submit"
      >
        {{
          editing
            ? t('common.save')
            : preview
              ? t('icsSubscriptions.add.submit')
              : t('icsSubscriptions.add.check')
        }}
      </UiButton>
    </template>
  </UiDialog>

  <UiDialog
    v-model:open="removeOpen"
    :title="t('icsSubscriptions.remove.title', { name: removeTarget?.name ?? '' })"
    :description="t('icsSubscriptions.remove.text')"
    :close-label="t('common.close')"
    testid="ics-subscription-remove-dialog"
  >
    <div class="flex flex-col gap-4">
      <FormAlert :message="removeError" />
      <UiCheckbox
        v-model="keepEvents"
        :label="t('icsSubscriptions.remove.keep')"
        :description="t('icsSubscriptions.remove.keepHint')"
        data-testid="ics-subscription-keep"
      />
    </div>
    <template #footer>
      <UiButton variant="ghost" @click="removeOpen = false">{{ t('common.cancel') }}</UiButton>
      <UiButton
        variant="danger"
        :loading="removing"
        data-testid="ics-subscription-remove-submit"
        @click="remove"
      >
        {{ t('icsSubscriptions.actions.remove') }}
      </UiButton>
    </template>
  </UiDialog>
</template>
