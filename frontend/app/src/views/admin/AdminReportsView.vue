<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { UiButton, UiCheckbox, UiDialog, UiField, UiInput, useToast } from '@scalendarplus/ui'
import AdminList from '@/components/admin/AdminList.vue'
import UserDialog from '@/components/admin/UserDialog.vue'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import {
  useAbuseReports,
  useAdminActions,
  useDateTime,
  type AbuseReport,
} from '@/composables/admin'
import { useForm, useValidators } from '@/composables/form'

const { t } = useI18n()
const toast = useToast()
const rules = useValidators()
const dateTime = useDateTime()
const resolved = ref(false)
const { query, items } = useAbuseReports(resolved)
const { resolve } = useAdminActions()

type Resolution = 'dismissed' | 'taken_down'
const pending = ref<{ report: AbuseReport; resolution: Resolution } | null>(null)
const open = ref(false)
const takedown = computed(() => pending.value?.resolution === 'taken_down')
/** The texts differ for share links and booking pages. */
const about = (report?: AbuseReport) => (report?.bookingPage ? 'page' : 'link')
const formRef = ref<HTMLFormElement>()
const form = useForm(
  { note: '' },
  {
    formRef,
    validate: (v) => ({ note: takedown.value ? rules.required(v.note) : undefined }),
  },
)

function ask(report: AbuseReport, resolution: Resolution) {
  pending.value = { report, resolution }
  form.reset({ note: '' })
  open.value = true
}

async function submit() {
  const p = pending.value
  if (!p) return
  if (!(await form.submit((v) => resolve(p.report.id, p.resolution, v.note.trim())))) return
  open.value = false
  toast.success(
    t(
      takedown.value
        ? `admin.reports.${about(p.report)}.takenDownDone`
        : 'admin.reports.dismissedDone',
    ),
  )
}

const selected = ref<string | null>(null)
const userOpen = ref(false)
function showCreator(id: string) {
  selected.value = id
  userOpen.value = true
}
</script>

<template>
  <SettingsCard :title="t('admin.reports.title')" :description="t('admin.reports.description')">
    <div class="flex flex-col gap-4">
      <UiCheckbox
        v-model="resolved"
        :label="t('admin.reports.showResolved')"
        data-testid="admin-reports-resolved"
      />
      <AdminList
        :pending="query.isPending.value"
        :error="query.error.value"
        :empty="items.length === 0"
        :empty-text="t(resolved ? 'admin.reports.emptyResolved' : 'admin.reports.empty')"
        :has-more="query.hasNextPage.value"
        :loading-more="query.isFetchingNextPage.value"
        testid="admin-reports"
        @retry="query.refetch()"
        @more="query.fetchNextPage()"
      >
        <li
          v-for="report in items"
          :key="report.id"
          class="flex flex-col gap-3 py-4 text-sm first:pt-0 last:pb-0"
          :data-testid="`admin-report-${report.id}`"
        >
          <div class="flex flex-col gap-1">
            <p class="font-medium break-words">
              {{ t(`abuse.reasons.${report.reason}`) }}:
              {{ report.bookingPage?.title ?? report.calendarName }}
              <template v-if="report.linkLabel"> ({{ report.linkLabel }})</template>
            </p>
            <p v-if="report.bookingPage" class="break-words text-on-surface-muted">
              {{ t('admin.reports.page.of', { calendar: report.calendarName }) }}
              <template v-if="report.linkActive">
                ·
                <a
                  :href="report.bookingPage.url"
                  target="_blank"
                  rel="noopener noreferrer"
                  class="rounded-sm break-all underline underline-offset-2 hover:text-on-surface focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-focus"
                  >{{ report.bookingPage.url }}</a
                >
              </template>
            </p>
            <p v-if="report.details" class="break-words whitespace-pre-line">
              {{ report.details }}
            </p>
            <p class="break-words text-on-surface-muted">
              {{ t('admin.reports.reported', { when: dateTime(report.createdAt) }) }}
              <template v-if="report.reporterEmail">
                · {{ t('admin.reports.reporter', { email: report.reporterEmail }) }}
              </template>
              ·
              {{ t(`admin.reports.${about(report)}.${report.linkActive ? 'active' : 'inactive'}`) }}
            </p>
            <p v-if="report.resolvedAt" class="break-words text-on-surface-muted">
              {{
                t(
                  report.resolution === 'taken_down'
                    ? 'admin.reports.takenDownAt'
                    : 'admin.reports.dismissedAt',
                  { when: dateTime(report.resolvedAt) },
                )
              }}<template v-if="report.note">: {{ report.note }}</template>
            </p>
          </div>
          <div class="flex flex-wrap gap-2">
            <template v-if="!report.resolvedAt">
              <UiButton
                variant="danger"
                size="sm"
                :data-testid="`admin-takedown-${report.id}`"
                @click="ask(report, 'taken_down')"
              >
                {{ t('admin.reports.takeDown') }}
              </UiButton>
              <UiButton
                variant="secondary"
                size="sm"
                :data-testid="`admin-dismiss-${report.id}`"
                @click="ask(report, 'dismissed')"
              >
                {{ t('admin.reports.dismiss') }}
              </UiButton>
            </template>
            <UiButton
              v-if="report.creator"
              variant="ghost"
              size="sm"
              @click="showCreator(report.creator.id)"
            >
              {{ t('admin.reports.creator', { name: report.creator.displayName }) }}
            </UiButton>
            <p v-else class="self-center text-on-surface-muted">
              {{ t('admin.reports.creatorGone') }}
            </p>
          </div>
        </li>
      </AdminList>
    </div>

    <UiDialog
      v-model:open="open"
      :title="
        takedown
          ? t(`admin.reports.${about(pending?.report)}.takeDownTitle`)
          : t('admin.reports.dismissTitle')
      "
      :description="
        t(`admin.reports.${about(pending?.report)}.${takedown ? 'takeDownText' : 'dismissText'}`)
      "
      :close-label="t('common.close')"
      testid="admin-report-dialog"
    >
      <form
        id="admin-report-form"
        ref="formRef"
        class="flex flex-col gap-5"
        novalidate
        data-testid="admin-report-form"
        @submit.prevent="submit"
      >
        <FormAlert :message="form.formError.value" />
        <UiField
          :label="t('admin.reports.note')"
          :hint="t('admin.reports.noteHint')"
          :errors="form.errors('note')"
          :required="takedown"
        >
          <UiInput
            v-model="form.values.note"
            maxlength="1000"
            autocomplete="off"
            data-testid="admin-report-note"
          />
        </UiField>
      </form>
      <template #footer>
        <UiButton variant="ghost" @click="open = false">{{ t('common.cancel') }}</UiButton>
        <UiButton
          type="submit"
          form="admin-report-form"
          :variant="takedown ? 'danger' : 'primary'"
          :loading="form.pending.value"
          data-testid="admin-report-submit"
        >
          {{ t(takedown ? 'admin.reports.takeDown' : 'admin.reports.dismiss') }}
        </UiButton>
      </template>
    </UiDialog>
    <UserDialog v-if="selected" :key="selected" v-model:open="userOpen" :user-id="selected" />
  </SettingsCard>
</template>
