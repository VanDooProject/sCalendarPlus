<script setup lang="ts">
import { ref, shallowRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQueryClient } from '@tanstack/vue-query'
import { ExternalLink, Pause, Pencil, Play, Plus, RefreshCw, Trash2 } from '@lucide/vue'
import { UiButton, UiDialog, useToast } from '@scalenderplus/ui'
import type { CalendarResponse, WebImportResponse } from '@scalenderplus/api-client'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import { refreshImports, useWebImports } from '@/composables/webImports'
import { call } from '@/lib/apiError'
import { errorMessage } from '@/lib/errorMessages'
import { approverName, intervalText, runErrorText } from '@/lib/importText'
import ImportDialog from './ImportDialog.vue'

/** The web pages imported into the calendar (`manage`): state, run, pause, edit, delete. */
const props = defineProps<{ calendar: CalendarResponse }>()

const { t, locale } = useI18n()
const toast = useToast()
const queryClient = useQueryClient()
const imports = useWebImports(() => props.calendar.id)
const busy = ref<string | null>(null)

const dialogOpen = ref(false)
const edited = shallowRef<WebImportResponse | null>(null)
function openDialog(item: WebImportResponse | null) {
  edited.value = item
  dialogOpen.value = true
}

const isDue = (item: WebImportResponse) =>
  !!item.nextRunAt && Date.parse(item.nextRunAt) <= Date.now()

const formatTime = (value: string) =>
  new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium', timeStyle: 'short' }).format(
    new Date(value),
  )

function statusText(item: WebImportResponse): string {
  if (item.pausedReason) return t(`imports.paused.${item.pausedReason}`)
  if (isDue(item)) return t('imports.running')
  const run = item.lastRun
  if (!run) return t('imports.neverRun')
  const at = formatTime(run.finishedAt)
  if (run.status === 'failed') return t('imports.lastFailed', { at })
  if (run.status === 'unchanged') return t('imports.lastUnchanged', { at })
  return t('imports.lastSucceeded', { at, found: run.found })
}

async function change(item: WebImportResponse, action: () => Promise<unknown>, done: string) {
  busy.value = item.id
  try {
    await action()
    toast.success(done)
  } catch (error) {
    toast.show({ variant: 'error', title: errorMessage(t, error) })
  } finally {
    busy.value = null
    await refreshImports(queryClient)
  }
}

const runNow = (item: WebImportResponse) =>
  change(
    item,
    () => call(api.POST('/api/v1/web-imports/{id}/run', { params: { path: { id: item.id } } })),
    t('imports.runStarted'),
  )

const setPaused = (item: WebImportResponse, paused: boolean) =>
  change(
    item,
    () =>
      call(
        api.PATCH('/api/v1/web-imports/{id}', {
          params: { path: { id: item.id }, header: { 'If-Match': item.etag } },
          body: { paused },
        }),
      ),
    paused ? t('imports.pausedNow') : t('imports.resumed'),
  )

const deleteOpen = ref(false)
const deleted = shallowRef<WebImportResponse | null>(null)
function askDelete(item: WebImportResponse) {
  deleted.value = item
  deleteOpen.value = true
}
async function remove() {
  const item = deleted.value
  if (!item) return
  await change(
    item,
    () =>
      call(
        api.DELETE('/api/v1/web-imports/{id}', {
          params: { path: { id: item.id }, header: { 'If-Match': item.etag } },
        }),
      ),
    t('imports.deleted'),
  )
  deleteOpen.value = false
}
</script>

<template>
  <SettingsCard :title="t('imports.title')" :description="t('imports.description')">
    <p v-if="imports.isPending.value" class="text-sm text-on-surface-muted">
      {{ t('common.loading') }}
    </p>
    <FormAlert v-else-if="imports.isError.value" :message="errorMessage(t, imports.error.value)" />
    <p
      v-else-if="imports.data.value?.length === 0"
      class="text-sm text-on-surface-muted"
      data-testid="imports-empty"
    >
      {{ t('imports.empty') }}
    </p>
    <ul v-else class="flex flex-col divide-y divide-border" data-testid="imports">
      <li
        v-for="item in imports.data.value"
        :key="item.id"
        class="flex flex-col gap-3 py-4 first:pt-0 last:pb-0"
        :data-testid="`import-${item.id}`"
      >
        <div class="flex min-w-0 flex-col gap-1 text-sm">
          <span class="font-medium">{{ item.name }}</span>
          <a
            :href="item.url"
            target="_blank"
            rel="noopener noreferrer"
            class="inline-flex max-w-full items-center gap-1 self-start text-primary underline-offset-2 hover:underline"
          >
            <span class="truncate">{{ item.url }}</span>
            <ExternalLink class="size-3.5 shrink-0" aria-hidden="true" />
          </a>
          <span class="text-on-surface-muted">
            {{ intervalText(t, item.intervalHours) }} · {{ statusText(item) }}
          </span>
          <span
            v-if="item.lastRun?.status === 'failed'"
            class="text-danger"
            data-testid="import-error"
          >
            {{ runErrorText(t, item.lastRun.error) }}
          </span>
          <span v-else-if="item.lastRun?.incomplete" class="text-on-surface-muted">
            {{ t('imports.incomplete') }}
          </span>
          <span class="text-on-surface-muted">
            {{
              item.approvers.length
                ? t('imports.approvedBy', {
                    names: item.approvers.map((a) => approverName(t, a)).join(', '),
                  })
                : t('imports.approvedByManagers')
            }}
          </span>
          <RouterLink
            v-if="item.pendingCount > 0"
            :to="{ name: 'approvals', query: { source: item.id } }"
            class="self-start font-medium text-primary underline-offset-2 hover:underline"
            data-testid="import-pending"
          >
            {{ t('imports.pending', { n: item.pendingCount }, item.pendingCount) }}
          </RouterLink>
        </div>
        <div class="flex flex-wrap gap-2">
          <UiButton
            v-if="item.pausedReason"
            variant="secondary"
            size="sm"
            :disabled="calendar.frozen"
            :loading="busy === item.id"
            data-testid="import-resume"
            @click="setPaused(item, false)"
          >
            <Play class="size-4" aria-hidden="true" />{{ t('imports.resume') }}
          </UiButton>
          <template v-else>
            <UiButton
              variant="secondary"
              size="sm"
              :disabled="calendar.frozen || isDue(item)"
              :loading="busy === item.id"
              data-testid="import-run"
              @click="runNow(item)"
            >
              <RefreshCw class="size-4" aria-hidden="true" />{{ t('imports.run') }}
            </UiButton>
            <UiButton
              variant="ghost"
              size="sm"
              :disabled="calendar.frozen || busy === item.id"
              data-testid="import-pause"
              @click="setPaused(item, true)"
            >
              <Pause class="size-4" aria-hidden="true" />{{ t('imports.pause') }}
            </UiButton>
          </template>
          <UiButton
            variant="ghost"
            size="sm"
            :disabled="calendar.frozen || busy === item.id"
            data-testid="import-edit"
            @click="openDialog(item)"
          >
            <Pencil class="size-4" aria-hidden="true" />{{ t('imports.edit') }}
          </UiButton>
          <UiButton
            variant="ghost"
            size="sm"
            :disabled="busy === item.id"
            data-testid="import-delete"
            @click="askDelete(item)"
          >
            <Trash2 class="size-4" aria-hidden="true" />{{ t('imports.delete') }}
          </UiButton>
        </div>
      </li>
    </ul>
    <template #footer>
      <UiButton
        variant="secondary"
        :disabled="calendar.frozen"
        data-testid="import-add"
        @click="openDialog(null)"
      >
        <Plus class="size-4" aria-hidden="true" />{{ t('imports.add') }}
      </UiButton>
    </template>
  </SettingsCard>

  <ImportDialog v-model:open="dialogOpen" :calendar="calendar" :item="edited" />

  <UiDialog
    v-model:open="deleteOpen"
    :title="t('imports.deleteTitle', { name: deleted?.name })"
    :description="t('imports.deleteHint')"
    :close-label="t('common.close')"
    testid="import-delete-dialog"
  >
    <template #footer>
      <UiButton variant="ghost" @click="deleteOpen = false">{{ t('common.cancel') }}</UiButton>
      <UiButton
        variant="danger"
        :loading="busy !== null"
        data-testid="import-delete-submit"
        @click="remove"
      >
        {{ t('imports.delete') }}
      </UiButton>
    </template>
  </UiDialog>
</template>
