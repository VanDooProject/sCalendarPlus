<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useMutation, useQuery, useQueryClient } from '@tanstack/vue-query'
import { Monitor, Smartphone } from '@lucide/vue'
import { UiButton, UiSpinner, useToast } from '@scalenderplus/ui'
import type { SessionResponse } from '@scalenderplus/api-client'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import { useSession } from '@/composables/session'
import { call } from '@/lib/apiError'
import { errorMessage } from '@/lib/errorMessages'
import { describeUserAgent } from '@/lib/userAgent'

const sessionsKey = ['me', 'sessions'] as const

const { t, locale } = useI18n()
const toast = useToast()
const queryClient = useQueryClient()
const { user } = useSession()

const sessions = useQuery({
  queryKey: sessionsKey,
  queryFn: async () => (await call(api.GET('/api/v1/auth/sessions'))).data.items,
})
const others = computed(() => sessions.data.value?.filter((s) => !s.current) ?? [])

const dateTime = computed(
  () =>
    new Intl.DateTimeFormat(locale.value, {
      dateStyle: 'medium',
      timeStyle: 'short',
      timeZone: user.value?.timeZone,
    }),
)

const rows = computed(
  () =>
    sessions.data.value?.map((session) => {
      const device = describeUserAgent(session.userAgent)
      return {
        session,
        mobile: device.mobile,
        name:
          device.browser && device.os
            ? t('settings.sessions.device', { browser: device.browser, os: device.os })
            : (device.browser ?? device.os ?? t('settings.sessions.unknownDevice')),
        details: [
          session.ipAddress,
          t('settings.sessions.signedIn', {
            date: dateTime.value.format(new Date(session.createdAt)),
          }),
          session.current
            ? null
            : t('settings.sessions.lastSeen', {
                date: dateTime.value.format(new Date(session.lastSeenAt)),
              }),
        ]
          .filter(Boolean)
          .join(' · '),
      }
    }) ?? [],
)

const refresh = () => queryClient.invalidateQueries({ queryKey: sessionsKey })

const revoke = useMutation({
  mutationFn: (session: SessionResponse) =>
    call(api.DELETE('/api/v1/auth/sessions/{id}', { params: { path: { id: session.id } } })),
  onSuccess: () => toast.success(t('settings.sessions.revoked')),
  onSettled: refresh,
})
const revokeOthers = useMutation({
  mutationFn: () => call(api.POST('/api/v1/auth/sessions/revoke-others')),
  onSuccess: () => toast.success(t('settings.sessions.othersRevoked')),
  onSettled: refresh,
})
</script>

<template>
  <SettingsCard
    :title="t('settings.sessions.title')"
    :description="t('settings.sessions.description')"
  >
    <div v-if="sessions.isPending.value" class="flex justify-center py-6">
      <UiSpinner class="size-6 text-primary" :label="t('common.loading')" />
    </div>
    <FormAlert
      v-else-if="sessions.isError.value"
      :message="errorMessage(t, sessions.error.value)"
    />
    <div v-else class="flex flex-col gap-5">
      <ul class="flex flex-col divide-y divide-border" data-testid="session-list">
        <li
          v-for="row in rows"
          :key="row.session.id"
          class="flex items-center gap-3 py-3 first:pt-0 last:pb-0"
          data-testid="session"
        >
          <component
            :is="row.mobile ? Smartphone : Monitor"
            class="size-5 shrink-0 text-on-surface-muted"
            aria-hidden="true"
          />
          <div class="flex min-w-0 flex-1 flex-col gap-0.5">
            <p class="flex flex-wrap items-center gap-2 font-medium">
              {{ row.name }}
              <span
                v-if="row.session.current"
                class="rounded-full bg-success-soft px-2 py-0.5 text-xs font-medium text-on-success-soft"
                data-testid="session-current"
              >
                {{ t('settings.sessions.current') }}
              </span>
            </p>
            <p class="text-sm break-words text-on-surface-muted">{{ row.details }}</p>
          </div>
          <UiButton
            v-if="!row.session.current"
            variant="ghost"
            size="sm"
            :aria-label="t('settings.sessions.revokeLabel', { device: row.name })"
            :loading="revoke.isPending.value && revoke.variables.value?.id === row.session.id"
            data-testid="session-revoke"
            @click="revoke.mutate(row.session)"
          >
            {{ t('settings.sessions.revoke') }}
          </UiButton>
        </li>
      </ul>
      <UiButton
        v-if="others.length > 0"
        variant="secondary"
        class="self-start"
        :loading="revokeOthers.isPending.value"
        data-testid="sessions-revoke-others"
        @click="revokeOthers.mutate()"
      >
        {{ t('settings.sessions.revokeOthers') }}
      </UiButton>
    </div>
  </SettingsCard>
</template>
