<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useMutation, useQuery, useQueryClient } from '@tanstack/vue-query'
import { Check, Copy, KeyRound, Plus } from '@lucide/vue'
import type { ApiTokenResponse } from '@scalenderplus/api-client'
import {
  UiAlert,
  UiButton,
  UiDialog,
  UiField,
  UiInput,
  UiSelect,
  UiSpinner,
  useToast,
} from '@scalenderplus/ui'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import { useForm, useValidators } from '@/composables/form'
import { useEmailVerified } from '@/composables/session'
import { call } from '@/lib/apiError'
import { errorMessage } from '@/lib/errorMessages'

/** Personal API tokens: list, create (the secret is shown once) and revoke. */
const tokensKey = ['api-tokens'] as const

const { t, locale } = useI18n()
const toast = useToast()
const queryClient = useQueryClient()
const rules = useValidators()
const verified = useEmailVerified()

const tokens = useQuery({
  queryKey: tokensKey,
  queryFn: async () => (await call(api.GET('/api/v1/api-tokens'))).data.items,
})

type Level = 'none' | 'read' | 'write'
const areas = ['events', 'calendars', 'groups', 'webhooks', 'account'] as const
type Area = (typeof areas)[number]

/** The access of an area as scopes: changing includes reading here (the api keeps them apart). Webhooks have one scope. */
const scopesOf = (area: Area, level: Level): string[] =>
  level === 'none'
    ? []
    : level === 'read'
      ? [`${area}:read`]
      : area === 'webhooks'
        ? ['webhooks:write']
        : [`${area}:read`, `${area}:write`]

const levels = computed(() =>
  (['none', 'read', 'write'] as const).map((value) => ({
    value,
    label: t(`apiTokens.levels.${value}`),
  })),
)
const levelsOf = (area: Area) =>
  levels.value.filter(
    (l) => l.value !== (area === 'account' ? 'write' : area === 'webhooks' ? 'read' : undefined),
  )

const expiries = computed(() => [
  ...['30', '90', '365'].map((n) => ({ value: n, label: t('apiTokens.expiryDays', { n }) })),
  { value: 'never', label: t('apiTokens.expiryNever') },
])

interface Values {
  name: string
  expiry: string
  events: Level
  calendars: Level
  groups: Level
  webhooks: Level
  account: Level
}
const initial: Values = {
  name: '',
  expiry: '90',
  events: 'read',
  calendars: 'read',
  groups: 'none',
  webhooks: 'none',
  account: 'none',
}
const createOpen = ref(false)
const formRef = ref<HTMLFormElement>()
const form = useForm<Values>(
  { ...initial },
  {
    formRef,
    validate: (v) => ({
      name: rules.required(v.name),
      // Shown below all areas.
      account: areas.every((a) => v[a] === 'none') ? t('apiTokens.accessRequired') : undefined,
    }),
  },
)
watch(createOpen, (open) => {
  if (open) form.reset({ ...initial })
})

/** The new token's secret while its dialog is open. */
const secret = ref<string | null>(null)
const secretOpen = computed({
  get: () => secret.value !== null,
  set: (open) => {
    if (!open) secret.value = null
  },
})

async function create() {
  await form.submit(async (v) => {
    const { data } = await call(
      api.POST('/api/v1/api-tokens', {
        body: {
          name: v.name.trim(),
          scopes: areas.flatMap((a) => scopesOf(a, v[a])),
          expiresInDays: v.expiry === 'never' ? null : Number(v.expiry),
        },
      }),
    )
    void queryClient.invalidateQueries({ queryKey: tokensKey })
    createOpen.value = false
    secret.value = data.token
  })
}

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

const revoking = ref<ApiTokenResponse | null>(null)
const revokeOpen = computed({
  get: () => revoking.value !== null,
  set: (open) => {
    if (!open) revoking.value = null
  },
})
const revoke = useMutation({
  mutationFn: (id: string) =>
    call(api.DELETE('/api/v1/api-tokens/{id}', { params: { path: { id } } })),
  onSuccess: () => {
    revoking.value = null
    toast.success(t('apiTokens.revoked'))
  },
  onError: (error) => toast.show({ variant: 'error', title: errorMessage(t, error) }),
  onSettled: () => queryClient.invalidateQueries({ queryKey: tokensKey }),
})

const date = (value: string) =>
  new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium' }).format(new Date(value))

/** "Events: Read and change, Groups and members: Read" */
function access(token: ApiTokenResponse): string {
  return areas
    .filter((a) => token.scopes.some((s) => s.startsWith(`${a}:`)))
    .map((a) => {
      const level = token.scopes.includes(`${a}:write`) ? 'write' : 'read'
      return `${t(`apiTokens.areas.${a}`)}: ${t(`apiTokens.levels.${level}`)}`
    })
    .join(', ')
}
</script>

<template>
  <div>
    <SettingsCard :title="t('apiTokens.title')" :description="t('apiTokens.description')">
      <div v-if="tokens.isPending.value" class="flex justify-center py-6">
        <UiSpinner class="size-6 text-primary" :label="t('common.loading')" />
      </div>
      <FormAlert v-else-if="tokens.isError.value" :message="errorMessage(t, tokens.error.value)" />
      <p
        v-else-if="tokens.data.value?.length === 0"
        class="text-sm text-on-surface-muted"
        data-testid="api-tokens-empty"
      >
        {{ t('apiTokens.none') }}
      </p>
      <ul v-else class="flex flex-col divide-y divide-border" data-testid="api-tokens">
        <li
          v-for="token in tokens.data.value"
          :key="token.id"
          class="flex flex-col gap-3 py-4 first:pt-0 last:pb-0 sm:flex-row sm:items-start sm:justify-between"
        >
          <div class="flex min-w-0 items-start gap-3 text-sm">
            <KeyRound class="mt-0.5 size-4 shrink-0 text-on-surface-muted" aria-hidden="true" />
            <div class="flex min-w-0 flex-col gap-0.5">
              <p class="font-medium break-words">{{ token.name }}</p>
              <p>
                <code class="font-mono text-on-surface-muted">{{ token.prefix }}…</code>
              </p>
              <p class="text-on-surface-muted">{{ access(token) }}</p>
              <p class="text-on-surface-muted">
                {{
                  [
                    t('apiTokens.createdOn', { date: date(token.createdAt) }),
                    token.lastUsedAt
                      ? t('apiTokens.lastUsed', { date: date(token.lastUsedAt) })
                      : t('apiTokens.neverUsed'),
                    token.expiresAt
                      ? t('apiTokens.expiresOn', { date: date(token.expiresAt) })
                      : t('apiTokens.noExpiry'),
                  ].join(' · ')
                }}
              </p>
              <UiAlert v-if="token.disabled" variant="warning" class="mt-2">
                {{ t('apiTokens.disabled') }}
              </UiAlert>
            </div>
          </div>
          <UiButton
            variant="secondary"
            size="sm"
            class="self-start"
            :aria-label="t('apiTokens.revokeOf', { name: token.name })"
            @click="revoking = token"
          >
            {{ t('apiTokens.revoke') }}
          </UiButton>
        </li>
      </ul>
      <template #footer>
        <p v-if="!verified" class="mr-auto text-sm text-on-surface-muted">
          {{ t('errors.code.email_not_verified') }}
        </p>
        <UiButton :disabled="!verified" data-testid="api-token-new" @click="createOpen = true">
          <Plus class="size-4" aria-hidden="true" />{{ t('apiTokens.create') }}
        </UiButton>
      </template>
    </SettingsCard>

    <UiDialog
      v-model:open="createOpen"
      :title="t('apiTokens.createTitle')"
      :close-label="t('common.close')"
      size="lg"
      testid="api-token-dialog"
    >
      <form
        id="api-token-form"
        ref="formRef"
        class="flex flex-col gap-5"
        novalidate
        data-testid="api-token-form"
        @submit.prevent="create"
      >
        <FormAlert :message="form.formError.value" />
        <UiField
          :label="t('apiTokens.name')"
          :hint="t('apiTokens.nameHint')"
          :errors="form.errors('name')"
          required
        >
          <UiInput
            v-model="form.values.name"
            maxlength="100"
            autocomplete="off"
            data-testid="api-token-name"
          />
        </UiField>
        <fieldset class="flex flex-col gap-3">
          <legend class="text-sm font-medium">{{ t('apiTokens.access') }}</legend>
          <p class="text-sm text-on-surface-muted">{{ t('apiTokens.accessHint') }}</p>
          <div class="grid grid-cols-1 gap-4 sm:grid-cols-2">
            <UiField v-for="area in areas" :key="area" :label="t(`apiTokens.areas.${area}`)">
              <UiSelect
                v-model="form.values[area]"
                :options="levelsOf(area)"
                :testid="`api-token-${area}`"
              />
            </UiField>
          </div>
          <p
            v-for="message in form.errors('account')"
            :key="message"
            role="alert"
            class="text-sm text-on-danger-soft"
            data-testid="api-token-scopes-error"
          >
            {{ message }}
          </p>
        </fieldset>
        <UiField :label="t('apiTokens.expiry')">
          <UiSelect v-model="form.values.expiry" :options="expiries" testid="api-token-expiry" />
        </UiField>
      </form>
      <template #footer>
        <UiButton variant="ghost" @click="createOpen = false">{{ t('common.cancel') }}</UiButton>
        <UiButton
          type="submit"
          form="api-token-form"
          :loading="form.pending.value"
          data-testid="api-token-create"
        >
          {{ t('apiTokens.create') }}
        </UiButton>
      </template>
    </UiDialog>

    <UiDialog
      v-model:open="secretOpen"
      :title="t('apiTokens.secretTitle')"
      :description="t('apiTokens.secretText')"
      :close-label="t('common.close')"
      testid="api-token-secret-dialog"
    >
      <div class="flex flex-col items-start gap-3">
        <code
          class="w-full rounded-lg border border-border bg-surface-muted px-3 py-2 font-mono text-sm break-all"
          :aria-label="t('apiTokens.secretLabel')"
          data-testid="api-token-secret"
          >{{ secret }}</code
        >
        <UiButton variant="secondary" size="sm" data-testid="api-token-copy" @click="copy">
          <Check v-if="copied" class="size-4" aria-hidden="true" />
          <Copy v-else class="size-4" aria-hidden="true" />
          {{ copied ? t('common.copied') : t('common.copy') }}
        </UiButton>
        <span class="sr-only" aria-live="polite">{{ copied ? t('common.copied') : '' }}</span>
      </div>
      <template #footer>
        <UiButton data-testid="api-token-done" @click="secret = null">
          {{ t('apiTokens.secretDone') }}
        </UiButton>
      </template>
    </UiDialog>

    <UiDialog
      v-model:open="revokeOpen"
      :title="t('apiTokens.revokeTitle', { name: revoking?.name ?? '' })"
      :description="t('apiTokens.revokeText')"
      :close-label="t('common.close')"
      testid="api-token-revoke-dialog"
    >
      <template #footer>
        <UiButton variant="ghost" @click="revoking = null">{{ t('common.cancel') }}</UiButton>
        <UiButton
          variant="danger"
          :loading="revoke.isPending.value"
          data-testid="api-token-revoke-confirm"
          @click="revoking && revoke.mutate(revoking.id)"
        >
          {{ t('apiTokens.revoke') }}
        </UiButton>
      </template>
    </UiDialog>
  </div>
</template>
