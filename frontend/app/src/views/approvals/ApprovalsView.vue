<script setup lang="ts">
import { computed, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { useQueryClient } from '@tanstack/vue-query'
import { Check, CheckCheck, ExternalLink, Pencil, TriangleAlert, X } from '@lucide/vue'
import { UiAlert, UiButton, UiCheckbox, useToast } from '@scalenderplus/ui'
import type { ApprovalContentResponse, ApprovalResponse } from '@scalenderplus/api-client'
import { api } from '@/api'
import EmptyState from '@/components/EmptyState.vue'
import FormAlert from '@/components/FormAlert.vue'
import PageHeader from '@/components/PageHeader.vue'
import ApprovalEditDialog from '@/components/imports/ApprovalEditDialog.vue'
import { refreshImports, useApprovals } from '@/composables/webImports'
import { call } from '@/lib/apiError'
import { errorMessage } from '@/lib/errorMessages'
import { whenText } from '@/lib/importText'

/** Imported entries that wait for my approval; `?source=` shows those of one import (mail links). */
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const toast = useToast()
const queryClient = useQueryClient()

const source = computed(() =>
  typeof route.query.source === 'string' && /^[0-9a-f-]{36}$/i.test(route.query.source)
    ? route.query.source
    : null,
)
const approvals = useApprovals(source)
const items = computed(() => approvals.data.value ?? [])

/** Below this the import had to guess (a date without a year, for example). */
const unsureBelow = 0.85

const selected = ref(new Set<string>())
watch(items, (now) => {
  const ids = new Set(now.map((i) => i.id))
  selected.value = new Set([...selected.value].filter((id) => ids.has(id)))
})
const allSelected = computed({
  get: () => items.value.length > 0 && selected.value.size === items.value.length,
  set: (all) => (selected.value = new Set(all ? items.value.map((i) => i.id) : [])),
})
function select(id: string, on: boolean) {
  const next = new Set(selected.value)
  if (on) next.add(id)
  else next.delete(id)
  selected.value = next
}

const busy = ref(false)
async function decide(ids: string[], decision: 'accept' | 'reject') {
  busy.value = true
  let done = 0
  let failed = 0
  try {
    for (let i = 0; i < ids.length; i += 200) {
      const { data } = await call(
        api.POST('/api/v1/approvals/decisions', {
          body: { ids: ids.slice(i, i + 200), decision },
        }),
      )
      failed += data.results.filter((r) => r.error).length
      done += data.results.filter((r) => !r.error).length
    }
    if (failed > 0) {
      toast.show({ variant: 'error', title: t('approvals.failed', { n: failed }, failed) })
    }
  } catch (error) {
    toast.show({ variant: 'error', title: errorMessage(t, error) })
  } finally {
    if (done > 0) toast.success(t(`approvals.done.${decision}`, { n: done }, done))
    busy.value = false
    await refreshImports(queryClient)
  }
}

const editOpen = ref(false)
const edited = shallowRef<ApprovalResponse | null>(null)
function edit(item: ApprovalResponse) {
  edited.value = item
  editOpen.value = true
}

/** The changes of an update as "before → after" lines. */
function changes(item: ApprovalResponse) {
  const { current, proposed } = item
  if (item.action !== 'update' || !current) return []
  const read = (c: ApprovalContentResponse, field: string) =>
    field === 'times'
      ? whenText(c, locale.value)
      : field === 'status'
        ? t(`approvals.status.${c.status}`)
        : ((c[field as 'title' | 'location' | 'description' | 'url'] as string | null) ?? '')
  return (item.changedFields ?? []).map((field) => ({
    field,
    before: read(current, field) || t('approvals.none'),
    after: read(proposed, field) || t('approvals.none'),
  }))
}
</script>

<template>
  <div class="mx-auto flex w-full max-w-4xl flex-col gap-6">
    <PageHeader :title="t('approvals.title')" :description="t('approvals.description')" />

    <p v-if="source" class="text-sm text-on-surface-muted" data-testid="approvals-filter">
      {{ t('approvals.filtered', { name: items[0]?.source.name ?? '' }) }}
      <button
        type="button"
        class="font-medium text-primary underline-offset-2 hover:underline"
        @click="router.replace({ name: 'approvals' })"
      >
        {{ t('approvals.showAll') }}
      </button>
    </p>

    <p v-if="approvals.isPending.value" class="text-sm text-on-surface-muted">
      {{ t('common.loading') }}
    </p>
    <FormAlert
      v-else-if="approvals.isError.value"
      :message="errorMessage(t, approvals.error.value)"
    />
    <EmptyState
      v-else-if="items.length === 0"
      :title="t('approvals.emptyTitle')"
      :description="t('approvals.empty')"
      data-testid="approvals-empty"
    >
      <template #icon><CheckCheck aria-hidden="true" /></template>
    </EmptyState>

    <template v-else>
      <div class="flex flex-wrap items-center gap-3">
        <UiCheckbox
          v-model="allSelected"
          :label="t('approvals.selectAll')"
          data-testid="approvals-select-all"
        />
        <div class="ml-auto flex gap-2">
          <UiButton
            variant="secondary"
            size="sm"
            :disabled="selected.size === 0 || busy"
            data-testid="approvals-reject-selected"
            @click="decide([...selected], 'reject')"
          >
            {{ t('approvals.rejectSelected') }}
          </UiButton>
          <UiButton
            size="sm"
            :disabled="selected.size === 0 || busy"
            data-testid="approvals-accept-selected"
            @click="decide([...selected], 'accept')"
          >
            {{ t('approvals.acceptSelected') }}
          </UiButton>
        </div>
      </div>

      <ul class="flex flex-col gap-4" data-testid="approvals">
        <li
          v-for="item in items"
          :key="item.id"
          class="flex flex-col gap-3 rounded-2xl border border-border bg-surface-raised p-5 shadow-xs"
          :data-testid="`approval-${item.id}`"
        >
          <div class="flex flex-wrap items-start gap-x-4 gap-y-1">
            <!-- Keyed: the checkbox reads its accessible name from the label only once. -->
            <UiCheckbox
              :key="item.proposed.title"
              :model-value="selected.has(item.id)"
              :label="item.proposed.title"
              :description="whenText(item.current ?? item.proposed, locale)"
              :data-testid="`approval-select-${item.id}`"
              @update:model-value="select(item.id, $event)"
            />
            <span
              class="ml-auto rounded-md bg-surface-hover px-2 py-0.5 text-xs font-medium text-on-surface"
            >
              {{ t(`approvals.action.${item.action}`) }}
            </span>
          </div>

          <dl v-if="changes(item).length" class="flex flex-col gap-2 text-sm">
            <div v-for="change in changes(item)" :key="change.field">
              <dt class="font-medium">{{ t(`approvals.field.${change.field}`) }}</dt>
              <dd class="break-words">
                <del class="text-on-surface-muted">{{ change.before }}</del>
                <span aria-hidden="true"> → </span>
                <ins class="no-underline">{{ change.after }}</ins>
              </dd>
            </div>
          </dl>
          <p v-else-if="item.action === 'cancel'" class="text-sm">
            {{ t('approvals.cancelHint') }}
          </p>
          <template v-else>
            <p v-if="item.proposed.location" class="text-sm">{{ item.proposed.location }}</p>
            <p
              v-if="item.proposed.description"
              class="line-clamp-4 text-sm whitespace-pre-line text-on-surface-muted"
            >
              {{ item.proposed.description }}
            </p>
          </template>

          <UiAlert v-if="item.duplicateOf" variant="warning" data-testid="approval-duplicate">
            <template #icon><TriangleAlert aria-hidden="true" /></template>
            {{ t('approvals.duplicate', { title: item.duplicateOf.title }) }}
          </UiAlert>
          <UiAlert
            v-if="item.confidence < unsureBelow"
            variant="warning"
            data-testid="approval-unsure"
          >
            <template #icon><TriangleAlert aria-hidden="true" /></template>
            {{ t('approvals.unsure') }}
          </UiAlert>

          <p class="text-sm text-on-surface-muted">
            {{ t('approvals.from', { calendar: item.calendar.name }) }}
            <a
              :href="item.proposed.url ?? item.sourceUrl"
              target="_blank"
              rel="noopener noreferrer"
              class="inline-flex items-center gap-1 text-primary underline-offset-2 hover:underline"
              >{{ item.source.name }}<ExternalLink class="size-3.5" aria-hidden="true"
            /></a>
            <template v-if="item.edited"> · {{ t('approvals.editedMark') }}</template>
          </p>

          <div class="flex flex-wrap gap-2">
            <UiButton
              size="sm"
              :disabled="busy"
              :aria-label="t('approvals.acceptName', { title: item.proposed.title })"
              :data-testid="`approval-accept-${item.id}`"
              @click="decide([item.id], 'accept')"
            >
              <Check class="size-4" aria-hidden="true" />{{ t('approvals.accept') }}
            </UiButton>
            <UiButton
              variant="secondary"
              size="sm"
              :disabled="busy"
              :aria-label="t('approvals.rejectName', { title: item.proposed.title })"
              :data-testid="`approval-reject-${item.id}`"
              @click="decide([item.id], 'reject')"
            >
              <X class="size-4" aria-hidden="true" />{{ t('approvals.reject') }}
            </UiButton>
            <UiButton
              v-if="item.action !== 'cancel'"
              variant="ghost"
              size="sm"
              :disabled="busy"
              :aria-label="t('approvals.editName', { title: item.proposed.title })"
              :data-testid="`approval-edit-${item.id}`"
              @click="edit(item)"
            >
              <Pencil class="size-4" aria-hidden="true" />{{ t('approvals.edit') }}
            </UiButton>
          </div>
        </li>
      </ul>
    </template>

    <ApprovalEditDialog v-model:open="editOpen" :item="edited" />
  </div>
</template>
