<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useMutation, useQuery, useQueryClient } from '@tanstack/vue-query'
import { Download, FileArchive } from '@lucide/vue'
import { UiAlert, UiButton, UiSpinner } from '@scalendarplus/ui'
import type { DataExportResponse } from '@scalendarplus/api-client'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import { call } from '@/lib/apiError'
import { errorMessage } from '@/lib/errorMessages'

/** Personal data export (`/me/export`): the worker builds a zip; polled while it is pending. */
const { t, locale } = useI18n()
const queryClient = useQueryClient()
const queryKey = ['me', 'export'] as const

const state = useQuery({
  queryKey,
  queryFn: async (): Promise<DataExportResponse> => (await call(api.GET('/api/v1/me/export'))).data,
  refetchInterval: (query) => (query.state.data?.status === 'pending' ? 3000 : false),
})
const request = useMutation({
  meta: { handlesErrors: true },
  mutationFn: async () => (await call(api.POST('/api/v1/me/export'))).data,
  onSuccess: (data) => queryClient.setQueryData(queryKey, data),
})

const status = computed(() => state.data.value?.status)
const error = computed(() => request.error.value ?? state.error.value)
const date = (value: string | null | undefined) =>
  value
    ? new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium' }).format(Date.parse(value))
    : ''
const size = computed(() => {
  const kilobytes = Math.max(1, Math.round((state.data.value?.size ?? 0) / 1000))
  return kilobytes < 1000
    ? `${new Intl.NumberFormat(locale.value).format(kilobytes)} kB`
    : `${new Intl.NumberFormat(locale.value, { maximumFractionDigits: 1 }).format(kilobytes / 1000)} MB`
})
</script>

<template>
  <SettingsCard :title="t('dataExport.title')" :description="t('dataExport.description')">
    <div class="flex flex-col items-start gap-4 text-sm" data-testid="data-export">
      <FormAlert :message="error ? errorMessage(t, error) : null" />
      <UiAlert v-if="status === 'failed'" variant="danger" data-testid="data-export-failed">
        {{ t('dataExport.failed') }}
      </UiAlert>
      <p
        v-if="status === 'pending'"
        class="flex items-center gap-2 text-on-surface-muted"
        role="status"
        data-testid="data-export-pending"
      >
        <UiSpinner class="size-4" aria-hidden="true" />{{ t('dataExport.pending') }}
      </p>
      <p v-else-if="status === 'ready'" role="status" data-testid="data-export-ready">
        {{
          t('dataExport.ready', {
            created: date(state.data.value?.completedAt),
            expires: date(state.data.value?.expiresAt),
          })
        }}
      </p>
      <div class="flex flex-wrap gap-3">
        <UiButton v-if="status === 'ready'" as-child>
          <a href="/api/v1/me/export/download" download data-testid="data-export-download">
            <Download class="size-4" aria-hidden="true" />{{ t('dataExport.download', { size }) }}
          </a>
        </UiButton>
        <UiButton
          v-if="status !== 'pending'"
          variant="secondary"
          :disabled="!status"
          :loading="request.isPending.value"
          data-testid="data-export-request"
          @click="request.mutate()"
        >
          <FileArchive class="size-4" aria-hidden="true" />{{
            status === 'ready' ? t('dataExport.again') : t('dataExport.request')
          }}
        </UiButton>
      </div>
    </div>
  </SettingsCard>
</template>
