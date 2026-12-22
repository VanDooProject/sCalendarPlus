<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useMutation, useQueryClient } from '@tanstack/vue-query'
import { BellRing, ExternalLink, Send } from '@lucide/vue'
import {
  UiAlert,
  UiButton,
  UiCheckbox,
  UiField,
  UiSelect,
  UiSpinner,
  useToast,
} from '@scalendarplus/ui'
import type { UpdateNotificationSettingsRequest } from '@scalendarplus/api-client'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import QrCode from '@/components/QrCode.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import {
  notificationSettingsKey,
  useNotificationSettings,
  type NotificationSettings,
} from '@/composables/notifications'
import { usePush } from '@/composables/push'
import { useConfig } from '@/config'
import { call } from '@/lib/apiError'
import { errorMessage, isApiError } from '@/lib/errorMessages'

/** How often to ask whether the chat is linked while the user is in Telegram. */
const pollInterval = 3000

const { t, te, locale } = useI18n()
const { emailEnabled } = useConfig()
const toast = useToast()
const queryClient = useQueryClient()

const createLink = useMutation({
  meta: { handlesErrors: true },
  mutationFn: async () => (await call(api.POST('/api/v1/me/telegram/link'))).data,
})
const link = computed(() => createLink.data.value)
const expired = ref(false)

const query = useNotificationSettings(
  computed(() => (link.value && !expired.value ? pollInterval : false)),
)
const telegram = computed(() => query.data.value?.settings.telegram)
const pushKey = computed(() => query.data.value?.settings.push.publicKey ?? null)
const { state: push, change: changePush } = usePush()
const types = computed(() => query.data.value?.settings.types ?? [])

watch(link, (current, _, onCleanup) => {
  expired.value = false
  if (!current) return
  const left = new Date(current.expiresAt).getTime() - Date.now()
  const timer = setTimeout(() => (expired.value = true), Math.max(0, left))
  onCleanup(() => clearTimeout(timer))
})

watch(
  () => telegram.value?.linked,
  (linked) => {
    if (!linked || !link.value) return
    createLink.reset()
    toast.success(t('settings.notifications.telegram.linkedToast'))
  },
)

const linkedSince = computed(() =>
  telegram.value?.linkedAt
    ? new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium' }).format(
        new Date(telegram.value.linkedAt),
      )
    : '',
)

const unlink = useMutation({
  mutationFn: async () => {
    await call(api.DELETE('/api/v1/me/telegram/link'))
  },
  onSuccess: async () => {
    await queryClient.invalidateQueries({ queryKey: notificationSettingsKey })
    toast.success(t('settings.notifications.telegram.unlinkedToast'))
  },
})

const sendTest = useMutation({
  mutationFn: async () => {
    await call(api.POST('/api/v1/me/telegram/test'))
  },
  onSuccess: () => toast.success(t('settings.notifications.telegram.testToast')),
})

const modes = computed(() =>
  (['on', 'silent', 'off'] as const).map((value) => ({
    value: value as string,
    label: t(`settings.notifications.modes.${value}`),
  })),
)

/** A type this version of the app does not know yet (api deployed first) shows its name. */
function typeLabel(type: string) {
  const key = `settings.notifications.types.${type}`
  return te(key) || te(key, 'en') ? t(key) : type
}

const change = useMutation({
  meta: { handlesErrors: true },
  mutationFn: async (body: UpdateNotificationSettingsRequest) => {
    const { data, response } = await call(
      api.PATCH('/api/v1/me/notifications', {
        params: { header: { 'If-Match': query.data.value?.etag ?? '*' } },
        body,
      }),
    )
    return { settings: data, etag: response.headers.get('ETag') } satisfies NotificationSettings
  },
  onSuccess: (next) => {
    queryClient.setQueryData(notificationSettingsKey, next)
    toast.success(t('settings.notifications.saved'))
  },
  onError: (error) => {
    if (isApiError(error, 'precondition_failed')) {
      void queryClient.invalidateQueries({ queryKey: notificationSettingsKey })
    }
    toast.show({
      variant: 'error',
      title: isApiError(error, 'feature_not_in_plan')
        ? t('settings.notifications.digest.notInPlan')
        : errorMessage(t, error),
    })
  },
})

const digests = computed(() =>
  (['off', 'daily', 'weekly'] as const).map((value) => ({
    value: value as string,
    label: t(`settings.notifications.digest.${value}`),
  })),
)
</script>

<template>
  <div class="flex flex-col gap-6">
    <SettingsCard
      v-if="pushKey"
      :title="t('settings.notifications.push.title')"
      :description="t('settings.notifications.push.description')"
    >
      <div v-if="push.isPending.value" class="flex justify-center py-6">
        <UiSpinner class="size-6 text-primary" :label="t('common.loading')" />
      </div>
      <FormAlert v-else-if="push.isError.value" :message="errorMessage(t, push.error.value)" />
      <div
        v-else-if="push.data.value?.status === 'on'"
        class="flex flex-wrap items-center justify-between gap-3"
      >
        <p class="flex items-center gap-2 text-sm" data-testid="push-on">
          <BellRing class="size-4" aria-hidden="true" />
          {{ t('settings.notifications.push.on') }}
        </p>
        <UiButton
          variant="secondary"
          :loading="changePush.isPending.value"
          data-testid="push-disable"
          @click="changePush.mutate(null)"
        >
          {{ t('settings.notifications.push.disable') }}
        </UiButton>
      </div>
      <UiButton
        v-else-if="push.data.value?.status === 'off'"
        class="self-start"
        :loading="changePush.isPending.value"
        data-testid="push-enable"
        @click="changePush.mutate(pushKey)"
      >
        {{ t('settings.notifications.push.enable') }}
      </UiButton>
      <p v-else class="text-sm text-on-surface-muted" data-testid="push-unavailable">
        {{ t(`settings.notifications.push.${push.data.value?.status ?? 'unsupported'}`) }}
      </p>
    </SettingsCard>

    <SettingsCard
      :title="t('settings.notifications.telegram.title')"
      :description="t('settings.notifications.telegram.description')"
    >
      <div v-if="query.isPending.value" class="flex justify-center py-6">
        <UiSpinner class="size-6 text-primary" :label="t('common.loading')" />
      </div>
      <FormAlert v-else-if="!telegram" :message="errorMessage(t, query.error.value)" />

      <div v-else-if="telegram.linked" class="flex flex-col gap-5" data-testid="telegram-linked">
        <div class="flex items-start gap-3">
          <span
            class="flex size-10 shrink-0 items-center justify-center rounded-xl bg-success-soft text-on-success-soft"
          >
            <Send class="size-5" aria-hidden="true" />
          </span>
          <div class="flex min-w-0 flex-col gap-0.5">
            <p class="font-medium break-words">
              {{ t('settings.notifications.telegram.linkedTo', { chat: telegram.chatName }) }}
            </p>
            <p class="text-sm text-on-surface-muted">
              {{ t('settings.notifications.telegram.since', { date: linkedSince }) }}
            </p>
          </div>
        </div>
        <div class="flex flex-wrap gap-2">
          <UiButton
            variant="secondary"
            :loading="sendTest.isPending.value"
            data-testid="telegram-test"
            @click="sendTest.mutate()"
          >
            {{ t('settings.notifications.telegram.test') }}
          </UiButton>
          <UiButton
            variant="ghost"
            class="text-on-danger-soft"
            :loading="unlink.isPending.value"
            data-testid="telegram-unlink"
            @click="unlink.mutate()"
          >
            {{ t('settings.notifications.telegram.unlink') }}
          </UiButton>
        </div>
      </div>

      <p
        v-else-if="!telegram.available"
        class="text-sm text-on-surface-muted"
        data-testid="telegram-unavailable"
      >
        {{ t('settings.notifications.telegram.unavailable') }}
      </p>

      <div v-else-if="link && !expired" class="flex flex-col gap-5" data-testid="telegram-linking">
        <div class="flex flex-col items-start gap-5 sm:flex-row">
          <QrCode
            :value="link.url"
            :label="t('settings.notifications.telegram.qrLabel')"
            class="size-40 shrink-0 border border-border p-1"
          />
          <div class="flex min-w-0 flex-col items-start gap-3 text-sm">
            <p>{{ t('settings.notifications.telegram.steps') }}</p>
            <a
              v-for="target in [
                { href: link.url, label: 'open', testid: 'telegram-open' },
                { href: link.groupUrl, label: 'openGroup', testid: 'telegram-open-group' },
              ]"
              :key="target.testid"
              :href="target.href"
              target="_blank"
              rel="noopener noreferrer"
              :data-testid="target.testid"
              class="inline-flex items-center gap-1.5 font-medium text-primary underline underline-offset-2 focus-visible:outline-2 focus-visible:outline-focus"
            >
              <ExternalLink class="size-4" aria-hidden="true" />
              {{ t(`settings.notifications.telegram.${target.label}`) }}
            </a>
            <p class="text-on-surface-muted">
              {{ t('settings.notifications.telegram.manual', { bot: `@${link.botUsername}` }) }}
            </p>
            <code
              class="max-w-full rounded-lg border border-border bg-surface-muted px-3 py-2 font-mono break-all"
              data-testid="telegram-command"
            >
              {{ link.command }}
            </code>
          </div>
        </div>
        <div class="flex flex-wrap items-center justify-between gap-3">
          <p class="flex items-center gap-2 text-sm text-on-surface-muted" role="status">
            <UiSpinner class="size-4" :label="t('common.loading')" />
            {{ t('settings.notifications.telegram.waiting') }}
          </p>
          <UiButton variant="ghost" @click="createLink.reset()">{{ t('common.cancel') }}</UiButton>
        </div>
      </div>

      <div v-else class="flex flex-col items-start gap-4" data-testid="telegram-not-linked">
        <UiAlert v-if="expired" variant="warning">
          {{ t('settings.notifications.telegram.expired') }}
        </UiAlert>
        <FormAlert
          :message="createLink.isError.value ? errorMessage(t, createLink.error.value) : null"
        />
        <UiButton
          :loading="createLink.isPending.value"
          data-testid="telegram-link"
          @click="createLink.mutate()"
        >
          {{ t('settings.notifications.telegram.link') }}
        </UiButton>
      </div>
    </SettingsCard>

    <SettingsCard
      v-if="telegram && (telegram.linked || emailEnabled || pushKey)"
      :title="t('settings.notifications.typesTitle')"
      :description="t('settings.notifications.typesDescription')"
    >
      <ul class="flex flex-col gap-4">
        <li
          v-for="item in types"
          :key="item.type"
          class="flex flex-col gap-2 sm:flex-row sm:items-center sm:justify-between"
        >
          <span class="text-sm font-medium">{{ typeLabel(item.type) }}</span>
          <div
            role="group"
            :aria-label="typeLabel(item.type)"
            class="flex flex-col gap-2 sm:flex-row sm:items-center sm:gap-4"
          >
            <template v-if="emailEnabled">
              <span v-if="item.email == null" class="text-sm text-on-surface-muted">{{
                t('settings.notifications.emailAlways')
              }}</span>
              <UiCheckbox
                v-else
                :model-value="item.email"
                :label="t('settings.notifications.email')"
                :disabled="change.isPending.value"
                :data-testid="`email-${item.type}`"
                @update:model-value="
                  (email) => change.mutate({ types: [{ type: item.type, email: email === true }] })
                "
              />
            </template>
            <UiCheckbox
              v-if="pushKey && item.push != null"
              :model-value="item.push"
              :label="t('settings.notifications.push.type')"
              :disabled="change.isPending.value"
              :data-testid="`push-${item.type}`"
              @update:model-value="
                (push) => change.mutate({ types: [{ type: item.type, push: push === true }] })
              "
            />
            <div v-if="telegram.linked" class="sm:w-56">
              <UiSelect
                :model-value="item.telegram"
                :options="modes"
                :disabled="change.isPending.value"
                :aria-label="t('settings.notifications.modeLabel', { type: typeLabel(item.type) })"
                :testid="`telegram-mode-${item.type}`"
                @update:model-value="
                  (mode) => mode && change.mutate({ types: [{ type: item.type, telegram: mode }] })
                "
              />
            </div>
          </div>
        </li>
      </ul>
    </SettingsCard>

    <SettingsCard
      v-if="telegram && (telegram.linked || emailEnabled)"
      :title="t('settings.notifications.digest.title')"
      :description="t('settings.notifications.digest.description')"
    >
      <UiField :label="t('settings.notifications.digest.label')" class="sm:w-56">
        <UiSelect
          :model-value="query.data.value?.settings.digest"
          :options="digests"
          :disabled="change.isPending.value"
          testid="digest"
          @update:model-value="(digest) => digest && change.mutate({ digest })"
        />
      </UiField>
    </SettingsCard>
  </div>
</template>
