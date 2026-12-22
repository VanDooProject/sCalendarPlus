<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQueryClient } from '@tanstack/vue-query'
import { X } from '@lucide/vue'
import {
  UiButton,
  UiCheckbox,
  UiDialog,
  UiField,
  UiInput,
  UiSelect,
  useToast,
} from '@scalendarplus/ui'
import type {
  CalendarResponse,
  ImportApproverResponse,
  WebImportResponse,
} from '@scalendarplus/api-client'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import TimeZonePicker from '@/components/TimeZonePicker.vue'
import { useGrants } from '@/composables/calendarSettings'
import { useForm, useValidators } from '@/composables/form'
import { useGroups, useMembers } from '@/composables/groups'
import { offerUpgrade } from '@/composables/paywall'
import { refreshImports } from '@/composables/webImports'
import { call } from '@/lib/apiError'
import { levelAtLeast } from '@/lib/calendarLevels'
import { isApiError } from '@/lib/errorMessages'
import { groupRoles } from '@/lib/groupRoles'
import { importIntervals, intervalText } from '@/lib/importText'

/** Add an import (`item` null) or change one: page, interval, wishes, and who approves. */
const props = defineProps<{ calendar: CalendarResponse; item: WebImportResponse | null }>()
const open = defineModel<boolean>('open', { default: false })

const { t } = useI18n()
const toast = useToast()
const queryClient = useQueryClient()
const rules = useValidators()
const formRef = ref<HTMLFormElement>()
const termsAccepted = ref(false)

const initial = () => ({
  url: props.item?.url ?? '',
  name: props.item?.name ?? '',
  intervalHours: String(props.item?.intervalHours ?? 168),
  timeZone: props.item?.timeZone ?? props.calendar.defaultTimeZone,
  hints: props.item?.hints ?? '',
  approval: props.item?.approval ?? 'always',
})
const form = useForm(initial(), {
  formRef,
  validate: (v) => ({ url: rules.required(v.url) }),
})

const approvers = ref<ImportApproverResponse[]>([])

watch(open, (isOpen) => {
  if (!isOpen) return
  form.reset(initial())
  approvers.value = (props.item?.approvers ?? []).map((a) => ({
    ...a,
    principal: { ...a.principal },
  }))
  termsAccepted.value = false
})

const intervals = computed(() => {
  const current = Number(form.values.intervalHours)
  return [...new Set([...importIntervals, current])]
    .sort((a, b) => a - b)
    .map((hours) => ({ value: String(hours), label: intervalText(t, hours) }))
})
const approvalOptions = computed(() => [
  { value: 'always', label: t('imports.form.approvalAlways') },
  { value: 'when_unsure', label: t('imports.form.approvalWhenUnsure') },
])
const roleOptions = computed(() =>
  groupRoles.map((role) => ({
    value: role as string,
    label:
      role === 'viewer'
        ? t('calendarSettings.sharing.minRoleAll')
        : t('calendarSettings.sharing.minRoleAtLeast', { role: t(`groups.roles.${role}`) }),
  })),
)

// Who can be chosen: whoever can read the calendar (its group and members, and its grants).
const groupId = computed(() =>
  props.calendar.owner.type === 'group' ? props.calendar.owner.id : '',
)
const groups = useGroups()
const members = useMembers(groupId, () => open.value && groupId.value !== '')
const grants = useGrants(() => props.calendar.id, open)

const keyOf = (type: string, id: string) => `${type}:${id}`
const names = computed(() => {
  const found = new Map<string, string>()
  if (groupId.value) {
    const name = groups.data.value?.find((g) => g.id === groupId.value)?.name
    if (name) found.set(keyOf('group', groupId.value), name)
    for (const m of members.data.value ?? []) found.set(keyOf('user', m.userId), m.displayName)
  }
  for (const g of grants.data.value ?? []) {
    if (levelAtLeast(g.level, 'read'))
      found.set(keyOf(g.principal.type, g.principal.id), g.principalName)
  }
  return found
})
const candidates = computed(() => {
  const chosen = new Set(approvers.value.map((a) => keyOf(a.principal.type, a.principal.id)))
  return [...names.value.entries()]
    .filter(([key]) => !chosen.has(key))
    .sort((a, b) => a[0].slice(0, 5).localeCompare(b[0].slice(0, 5)) || a[1].localeCompare(b[1]))
    .map(([value, name]) => ({
      value,
      label: value.startsWith('group:')
        ? t('calendarSettings.sharing.groupOption', { group: name })
        : name,
    }))
})

function add(key: string | undefined) {
  if (!key) return
  const [type, id] = key.split(':') as [string, string]
  approvers.value.push({
    principal: { type, id, minRole: type === 'group' ? 'viewer' : null },
    name: names.value.get(key) ?? '',
    notify: true,
  })
}
function remove(index: number) {
  approvers.value.splice(index, 1)
}

async function submit() {
  const item = props.item
  const ok = await form.submit(async (v) => {
    const body = {
      url: v.url.trim(),
      name: v.name.trim(),
      intervalHours: Number(v.intervalHours),
      timeZone: v.timeZone,
      hints: v.hints.trim(),
      approval: v.approval,
      approvers: approvers.value.map(({ principal, notify }) => ({ principal, notify })),
    }
    if (item) {
      await call(
        api.PATCH('/api/v1/web-imports/{id}', {
          params: { path: { id: item.id }, header: { 'If-Match': item.etag } },
          body,
        }),
      )
    } else {
      await call(
        api.POST('/api/v1/calendars/{id}/web-imports', {
          params: { path: { id: props.calendar.id } },
          body: { ...body, termsAccepted: termsAccepted.value },
        }),
      )
    }
    open.value = false
    toast.success(item ? t('imports.saved') : t('imports.added'))
  })
  if (!ok) offerUpgrade(form.lastError.value)
  if (ok || isApiError(form.lastError.value, 'precondition_failed'))
    await refreshImports(queryClient)
}
</script>

<template>
  <UiDialog
    v-model:open="open"
    :title="item ? t('imports.form.editTitle') : t('imports.form.addTitle')"
    :description="t('imports.form.description')"
    :close-label="t('common.close')"
    size="lg"
    testid="import-dialog"
  >
    <form
      id="import-form"
      ref="formRef"
      data-testid="import-form-element"
      class="flex flex-col gap-5"
      novalidate
      @submit.prevent="submit"
    >
      <FormAlert :message="form.formError.value" />
      <UiField
        :label="t('imports.form.url')"
        :hint="t('imports.form.urlHint')"
        :errors="form.errors('url')"
        required
      >
        <UiInput
          v-model="form.values.url"
          type="url"
          maxlength="2000"
          placeholder="https://www.example.com/events"
          autocomplete="off"
          data-testid="import-url"
        />
      </UiField>
      <UiField
        :label="t('imports.form.name')"
        :hint="t('imports.form.nameHint')"
        :errors="form.errors('name')"
      >
        <UiInput
          v-model="form.values.name"
          maxlength="100"
          autocomplete="off"
          data-testid="import-name"
        />
      </UiField>
      <UiField
        :label="t('imports.form.hints')"
        :hint="t('imports.form.hintsHint')"
        :errors="form.errors('hints')"
      >
        <UiInput
          v-model="form.values.hints"
          maxlength="500"
          autocomplete="off"
          data-testid="import-hints"
        />
      </UiField>
      <UiField :label="t('imports.form.interval')" :errors="form.errors('intervalHours')">
        <UiSelect
          v-model="form.values.intervalHours"
          :options="intervals"
          testid="import-interval"
        />
      </UiField>
      <UiField :label="t('imports.form.timeZone')" :errors="form.errors('timeZone')">
        <TimeZonePicker v-model="form.values.timeZone" />
      </UiField>

      <UiField
        :label="t('imports.form.approval')"
        :hint="
          form.values.approval === 'always'
            ? t('imports.form.approvalAlwaysHint')
            : t('imports.form.approvalWhenUnsureHint')
        "
        :errors="form.errors('approval')"
      >
        <UiSelect
          v-model="form.values.approval"
          :options="approvalOptions"
          testid="import-approval"
        />
      </UiField>

      <fieldset class="flex flex-col gap-3" data-testid="import-approvers">
        <legend class="mb-1 text-sm font-medium">{{ t('imports.approvers.title') }}</legend>
        <p class="-mt-1 text-sm text-on-surface-muted">{{ t('imports.approvers.hint') }}</p>
        <ul v-if="approvers.length" class="flex flex-col divide-y divide-border">
          <li
            v-for="(approver, index) in approvers"
            :key="approver.principal.id"
            class="flex flex-col gap-2 py-3"
            :data-testid="`approver-${approver.principal.id}`"
          >
            <div class="flex items-center gap-2">
              <span class="min-w-0 flex-1 truncate text-sm font-medium">
                {{ approver.name || t('imports.approvers.gone') }}
              </span>
              <div v-if="approver.principal.type === 'group'" class="w-44">
                <UiSelect
                  :model-value="approver.principal.minRole ?? 'viewer'"
                  :options="roleOptions"
                  :aria-label="t('imports.approvers.roleOf', { name: approver.name })"
                  :testid="`approver-role-${approver.principal.id}`"
                  @update:model-value="approver.principal.minRole = $event ?? 'viewer'"
                />
              </div>
              <UiButton
                variant="ghost"
                size="icon"
                :aria-label="t('imports.approvers.remove', { name: approver.name })"
                @click="remove(index)"
              >
                <X class="size-4" aria-hidden="true" />
              </UiButton>
            </div>
            <UiCheckbox
              v-model="approver.notify"
              :label="t('imports.approvers.notify')"
              :data-testid="`approver-notify-${approver.principal.id}`"
            />
          </li>
        </ul>
        <!-- Remounted after each pick, so it shows the placeholder again. -->
        <UiSelect
          v-if="candidates.length"
          :key="approvers.length"
          :options="candidates"
          :placeholder="t('imports.approvers.add')"
          :aria-label="t('imports.approvers.add')"
          testid="approver-add"
          @update:model-value="add"
        />
      </fieldset>

      <UiCheckbox
        v-if="!item"
        v-model="termsAccepted"
        :label="t('imports.form.terms')"
        :description="t('imports.form.termsHint')"
        data-testid="import-terms"
      />
    </form>
    <template #footer>
      <UiButton variant="ghost" @click="open = false">{{ t('common.cancel') }}</UiButton>
      <UiButton
        type="submit"
        form="import-form"
        :disabled="!item && !termsAccepted"
        :loading="form.pending.value"
        data-testid="import-submit"
      >
        {{ item ? t('common.save') : t('imports.add') }}
      </UiButton>
    </template>
  </UiDialog>
</template>
