<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import {
  Check,
  Copy,
  Pause,
  Pencil,
  Play,
  Plus,
  ScrollText,
  Trash2,
  Webhook as WebhookIcon,
} from '@lucide/vue'
import type {
  components,
  WebhookDeliveryResponse,
  WebhookResponse,
} from '@scalendarplus/api-client'
import {
  UiAlert,
  UiButton,
  UiCheckbox,
  UiDialog,
  UiField,
  UiInput,
  UiSpinner,
  useToast,
} from '@scalendarplus/ui'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import { useCalendars } from '@/composables/calendars'
import { useFeedLabels } from '@/composables/feeds'
import { useForm, useValidators } from '@/composables/form'
import { useEmailVerified } from '@/composables/session'
import { call } from '@/lib/apiError'
import { errorMessage } from '@/lib/errorMessages'

type UpdateWebhookRequest = components['schemas']['UpdateWebhookRequest']

/** The user's webhooks: add (the signing secret is shown once), change, pause, test, and the delivery log. */
const webhooksKey = ['webhooks'] as const
const eventTypes = ['event.created', 'event.updated', 'event.deleted', 'calendar.updated'] as const

const { t, te } = useI18n()
const toast = useToast()
const queryClient = useQueryClient()
const rules = useValidators()
const verified = useEmailVerified()
const { formatDateTime } = useFeedLabels()
const calendars = useCalendars()

const webhooks = useQuery({
  queryKey: webhooksKey,
  queryFn: async () => (await call(api.GET('/api/v1/webhooks'))).data,
})
const items = computed(() => webhooks.data.value?.items ?? [])
const refresh = () => queryClient.invalidateQueries({ queryKey: webhooksKey })

/** Dots separate levels in message keys, so types are looked up with underscores. */
const typeLabel = (type: string) => {
  const key = `webhooks.types.${type.replace('.', '_')}`
  return te(key) ? t(key) : type
}
const reason = (error: string | null | undefined) => {
  const key = `webhooks.reasons.${error}`
  return te(key) ? t(key) : t('webhooks.reasons.http_error')
}

function calendarNames(webhook: WebhookResponse): string {
  const known = webhook.calendarIds
    .map((id) => calendars.data.value?.find((c) => c.id === id)?.name)
    .filter((name) => name !== undefined)
  const gone = webhook.calendarIds.length - known.length
  return [...known, ...(gone && calendars.data.value ? [t('webhooks.gone', gone)] : [])].join(', ')
}

// Adding and changing share the dialog.
interface Values {
  name: string
  url: string
  calendarIds: string[]
  events: string[]
}
const blank = (): Values => ({ name: '', url: '', calendarIds: [], events: eventTypes.slice(0, 3) })
const formOpen = ref(false)
const editing = ref<WebhookResponse | null>(null)
const formRef = ref<HTMLFormElement>()
const form = useForm<Values>(blank(), {
  formRef,
  validate: (v) => ({
    url: /^https?:\/\/[^\s@]+$/i.test(v.url.trim()) ? undefined : t('webhooks.urlInvalid'),
    name: editing.value ? rules.required(v.name) : undefined,
    calendarIds: v.calendarIds.length ? undefined : t('webhooks.calendarsRequired'),
    events: v.events.length ? undefined : t('webhooks.eventsRequired'),
  }),
})

function openForm(webhook: WebhookResponse | null) {
  editing.value = webhook
  form.reset(
    webhook
      ? {
          name: webhook.name,
          url: webhook.url,
          calendarIds: [...webhook.calendarIds],
          events: [...webhook.events],
        }
      : blank(),
  )
  formOpen.value = true
}

function choose(field: 'calendarIds' | 'events', value: string, chosen: boolean) {
  const rest = form.values[field].filter((v) => v !== value)
  form.values[field] = chosen ? [...rest, value] : rest
}

/** The new webhook's signing secret while its dialog is open. */
const secret = ref<string | null>(null)
const secretOpen = computed({
  get: () => secret.value !== null,
  set: (open) => {
    if (!open) secret.value = null
  },
})

async function save() {
  await form.submit(async (v) => {
    const { calendarIds, events } = v
    const body = { name: v.name.trim() || null, url: v.url.trim(), calendarIds, events }
    if (editing.value) {
      await patch(editing.value.id, body)
      toast.success(t('webhooks.saved'))
    } else {
      secret.value = (await call(api.POST('/api/v1/webhooks', { body }))).data.secret
    }
    formOpen.value = false
    await refresh()
  })
}

const patch = (id: string, body: UpdateWebhookRequest) =>
  call(api.PATCH('/api/v1/webhooks/{id}', { params: { path: { id } }, body }))

const copied = ref(false)
async function copy() {
  if (!secret.value) return
  try {
    await navigator.clipboard.writeText(secret.value)
    copied.value = true
    setTimeout(() => (copied.value = false), 2000)
  } catch {
    copied.value = false
  }
}

const busy = ref(false)
async function act(action: () => Promise<unknown>) {
  busy.value = true
  try {
    await action()
  } catch (error) {
    toast.show({ variant: 'error', title: errorMessage(t, error) })
  } finally {
    busy.value = false
    await refresh()
  }
}
const toggle = (webhook: WebhookResponse) =>
  act(() => patch(webhook.id, { enabled: !webhook.enabled }))

const removing = ref<WebhookResponse | null>(null)
const removeOpen = computed({
  get: () => removing.value !== null,
  set: (open) => {
    if (!open) removing.value = null
  },
})
const remove = (webhook: WebhookResponse) =>
  act(async () => {
    await call(api.DELETE('/api/v1/webhooks/{id}', { params: { path: { id: webhook.id } } }))
    removing.value = null
    toast.success(t('webhooks.removed'))
  })

// The delivery log; looks again while something waits.
const logId = ref<string | null>(null)
const logWebhook = computed(() => items.value.find((w) => w.id === logId.value))
const logOpen = computed({
  get: () => logId.value !== null,
  set: (open) => {
    if (!open) logId.value = null
  },
})
const deliveries = useQuery({
  queryKey: computed(() => ['webhook-deliveries', logId.value]),
  enabled: logOpen,
  staleTime: 0,
  queryFn: async () =>
    (
      await call(
        api.GET('/api/v1/webhooks/{id}/deliveries', { params: { path: { id: logId.value! } } }),
      )
    ).data.items,
  refetchInterval: (query) =>
    query.state.data?.some((d) => d.status === 'pending') ? 3000 : false,
})
const sendTest = () =>
  act(async () => {
    await call(api.POST('/api/v1/webhooks/{id}/test', { params: { path: { id: logId.value! } } }))
    await deliveries.refetch()
  })

function deliveryText(d: WebhookDeliveryResponse): string {
  if (d.status === 'succeeded') return t('webhooks.status.succeeded')
  const failure = d.error
    ? `${reason(d.error)}${d.responseCode ? ` (HTTP ${d.responseCode})` : ''}`
    : ''
  return [t(`webhooks.status.${d.status === 'failed' ? 'failed' : 'pending'}`), failure]
    .filter(Boolean)
    .join(' · ')
}
</script>

<template>
  <div>
    <SettingsCard :title="t('webhooks.title')" :description="t('webhooks.description')">
      <div v-if="webhooks.isPending.value" class="flex justify-center py-6">
        <UiSpinner class="size-6 text-primary" :label="t('common.loading')" />
      </div>
      <FormAlert
        v-else-if="webhooks.isError.value"
        :message="errorMessage(t, webhooks.error.value)"
      />
      <UiAlert v-else-if="webhooks.data.value?.max === 0 && !items.length" variant="info">
        {{ t('webhooks.notInPlan') }}
      </UiAlert>
      <p
        v-else-if="!items.length"
        class="text-sm text-on-surface-muted"
        data-testid="webhooks-empty"
      >
        {{ t('webhooks.none') }}
      </p>
      <ul v-else class="flex flex-col divide-y divide-border" data-testid="webhooks">
        <li
          v-for="webhook in items"
          :key="webhook.id"
          class="flex flex-col gap-3 py-4 first:pt-0 last:pb-0"
        >
          <div class="flex min-w-0 items-start gap-3 text-sm">
            <WebhookIcon class="mt-0.5 size-4 shrink-0 text-on-surface-muted" aria-hidden="true" />
            <div class="flex min-w-0 flex-col gap-0.5">
              <p class="font-medium break-words">{{ webhook.name }}</p>
              <p class="break-all text-on-surface-muted">{{ webhook.url }}</p>
              <p class="text-on-surface-muted">{{ calendarNames(webhook) }}</p>
              <p class="text-on-surface-muted">{{ webhook.events.map(typeLabel).join(', ') }}</p>
              <UiAlert v-if="webhook.overLimit" variant="warning" class="mt-2">
                {{ t('webhooks.overLimit') }}
              </UiAlert>
              <UiAlert v-else-if="webhook.disabledByFailures" variant="warning" class="mt-2">
                {{ t('webhooks.disabledByFailures') }}
              </UiAlert>
              <p v-else-if="!webhook.enabled">{{ t('webhooks.off') }}</p>
              <p v-else-if="webhook.failureCount && webhook.nextAttemptAt">
                {{ t('webhooks.failing', { when: formatDateTime(webhook.nextAttemptAt) }) }}
              </p>
            </div>
          </div>
          <div class="flex flex-wrap gap-2">
            <UiButton
              variant="secondary"
              size="sm"
              :aria-label="t('webhooks.logOf', { name: webhook.name })"
              data-testid="webhook-log"
              @click="logId = webhook.id"
            >
              <ScrollText class="size-4" aria-hidden="true" />{{ t('webhooks.log') }}
            </UiButton>
            <UiButton
              variant="secondary"
              size="sm"
              :disabled="!verified"
              :aria-label="t('webhooks.editOf', { name: webhook.name })"
              data-testid="webhook-edit"
              @click="openForm(webhook)"
            >
              <Pencil class="size-4" aria-hidden="true" />{{ t('webhooks.edit') }}
            </UiButton>
            <UiButton
              variant="secondary"
              size="sm"
              :disabled="!verified || busy"
              :aria-label="
                t(webhook.enabled ? 'webhooks.pauseOf' : 'webhooks.resumeOf', {
                  name: webhook.name,
                })
              "
              data-testid="webhook-toggle"
              @click="toggle(webhook)"
            >
              <component :is="webhook.enabled ? Pause : Play" class="size-4" aria-hidden="true" />{{
                t(webhook.enabled ? 'webhooks.pause' : 'webhooks.resume')
              }}
            </UiButton>
            <UiButton
              variant="secondary"
              size="sm"
              :aria-label="t('webhooks.removeOf', { name: webhook.name })"
              data-testid="webhook-remove"
              @click="removing = webhook"
            >
              <Trash2 class="size-4" aria-hidden="true" />{{ t('webhooks.remove') }}
            </UiButton>
          </div>
        </li>
      </ul>
      <template #footer>
        <p v-if="!verified" class="mr-auto text-sm text-on-surface-muted">
          {{ t('errors.code.email_not_verified') }}
        </p>
        <UiButton
          :disabled="!verified || webhooks.data.value?.max === 0"
          data-testid="webhook-new"
          @click="openForm(null)"
        >
          <Plus class="size-4" aria-hidden="true" />{{ t('webhooks.add') }}
        </UiButton>
      </template>
    </SettingsCard>

    <UiDialog
      v-model:open="formOpen"
      :title="t(editing ? 'webhooks.editTitle' : 'webhooks.addTitle')"
      :close-label="t('common.close')"
      size="lg"
      testid="webhook-dialog"
    >
      <form
        id="webhook-form"
        ref="formRef"
        class="flex flex-col gap-5"
        novalidate
        data-testid="webhook-form"
        @submit.prevent="save"
      >
        <FormAlert :message="form.formError.value" />
        <UiField
          :label="t('webhooks.url')"
          :hint="t('webhooks.urlHint')"
          :errors="form.errors('url')"
          required
        >
          <UiInput
            v-model="form.values.url"
            type="url"
            maxlength="2000"
            autocomplete="off"
            data-testid="webhook-url"
          />
        </UiField>
        <UiField
          :label="t('webhooks.name')"
          :hint="editing ? undefined : t('webhooks.nameHint')"
          :errors="form.errors('name')"
        >
          <UiInput
            v-model="form.values.name"
            maxlength="100"
            autocomplete="off"
            data-testid="webhook-name"
          />
        </UiField>
        <fieldset class="flex flex-col gap-3">
          <legend class="mb-3 text-sm font-medium">{{ t('webhooks.calendars') }}</legend>
          <UiCheckbox
            v-for="calendar in calendars.data.value"
            :key="calendar.id"
            :model-value="form.values.calendarIds.includes(calendar.id)"
            :label="calendar.name"
            :data-testid="`webhook-calendar-${calendar.id}`"
            @update:model-value="choose('calendarIds', calendar.id, $event)"
          />
          <p
            v-for="message in form.errors('calendarIds')"
            :key="message"
            role="alert"
            class="text-sm text-on-danger-soft"
            data-testid="webhook-calendars-error"
          >
            {{ message }}
          </p>
        </fieldset>
        <fieldset class="flex flex-col gap-3">
          <legend class="mb-3 text-sm font-medium">{{ t('webhooks.events') }}</legend>
          <UiCheckbox
            v-for="type in eventTypes"
            :key="type"
            :model-value="form.values.events.includes(type)"
            :label="typeLabel(type)"
            :data-testid="`webhook-type-${type}`"
            @update:model-value="choose('events', type, $event)"
          />
          <p
            v-for="message in form.errors('events')"
            :key="message"
            role="alert"
            class="text-sm text-on-danger-soft"
          >
            {{ message }}
          </p>
        </fieldset>
      </form>
      <template #footer>
        <UiButton variant="ghost" @click="formOpen = false">{{ t('common.cancel') }}</UiButton>
        <UiButton
          type="submit"
          form="webhook-form"
          :loading="form.pending.value"
          data-testid="webhook-save"
        >
          {{ t(editing ? 'common.save' : 'webhooks.add') }}
        </UiButton>
      </template>
    </UiDialog>

    <UiDialog
      v-model:open="secretOpen"
      :title="t('webhooks.secretTitle')"
      :description="t('webhooks.secretText')"
      :close-label="t('common.close')"
      testid="webhook-secret-dialog"
    >
      <div class="flex flex-col items-start gap-3">
        <code
          class="w-full rounded-lg border border-border bg-surface-muted px-3 py-2 font-mono text-sm break-all"
          data-testid="webhook-secret"
          >{{ secret }}</code
        >
        <UiButton variant="secondary" size="sm" @click="copy">
          <Check v-if="copied" class="size-4" aria-hidden="true" />
          <Copy v-else class="size-4" aria-hidden="true" />
          {{ copied ? t('common.copied') : t('common.copy') }}
        </UiButton>
        <span class="sr-only" aria-live="polite">{{ copied ? t('common.copied') : '' }}</span>
      </div>
      <template #footer>
        <UiButton data-testid="webhook-secret-done" @click="secret = null">
          {{ t('webhooks.secretDone') }}
        </UiButton>
      </template>
    </UiDialog>

    <UiDialog
      v-model:open="logOpen"
      :title="t('webhooks.logTitle', { name: logWebhook?.name ?? '' })"
      :description="t('webhooks.logText')"
      :close-label="t('common.close')"
      size="lg"
      testid="webhook-log-dialog"
    >
      <div v-if="deliveries.isPending.value" class="flex justify-center py-6">
        <UiSpinner class="size-6 text-primary" :label="t('common.loading')" />
      </div>
      <FormAlert
        v-else-if="deliveries.isError.value"
        :message="errorMessage(t, deliveries.error.value)"
      />
      <p v-else-if="!deliveries.data.value?.length" class="text-sm text-on-surface-muted">
        {{ t('webhooks.logEmpty') }}
      </p>
      <ul v-else class="flex flex-col divide-y divide-border text-sm" data-testid="webhook-entries">
        <li v-for="d in deliveries.data.value" :key="d.id" class="flex flex-col gap-0.5 py-3">
          <p class="font-medium">{{ typeLabel(d.type) }}</p>
          <p>{{ deliveryText(d) }}</p>
          <p class="text-on-surface-muted">
            {{ formatDateTime(d.occurredAt) }} · {{ t('webhooks.attempts', d.attempts) }}
          </p>
        </li>
      </ul>
      <template #footer>
        <UiButton
          variant="secondary"
          :loading="busy"
          :disabled="!verified || !logWebhook?.enabled || logWebhook.overLimit"
          data-testid="webhook-test"
          @click="sendTest"
        >
          {{ t('webhooks.test') }}
        </UiButton>
      </template>
    </UiDialog>

    <UiDialog
      v-model:open="removeOpen"
      :title="t('webhooks.removeTitle', { name: removing?.name ?? '' })"
      :description="t('webhooks.removeText')"
      :close-label="t('common.close')"
      testid="webhook-remove-dialog"
    >
      <template #footer>
        <UiButton variant="ghost" @click="removing = null">{{ t('common.cancel') }}</UiButton>
        <UiButton
          variant="danger"
          :loading="busy"
          data-testid="webhook-remove-confirm"
          @click="removing && remove(removing)"
        >
          {{ t('webhooks.remove') }}
        </UiButton>
      </template>
    </UiDialog>
  </div>
</template>
