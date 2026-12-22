<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ArrowRightLeft, Snowflake } from '@lucide/vue'
import {
  UiAlert,
  UiButton,
  UiCheckbox,
  UiDialog,
  UiField,
  UiSelect,
  useToast,
} from '@scalenderplus/ui'
import type { CalendarResponse } from '@scalenderplus/api-client'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import { useForm } from '@/composables/form'
import { useGroups } from '@/composables/groups'
import { call } from '@/lib/apiError'
import { calendarErrorMessage, roleDefaultLevels } from '@/lib/calendarLevels'
import { isApiError } from '@/lib/errorMessages'
import { asRole, canEditGroup } from '@/lib/groupRoles'

/**
 * `POST /calendars/{id}/transfer` (owners): to a group the user administers, or from a group to the
 * user. A calendar over the new owner's plan limit gets frozen; the api answers
 * `409 transfer_would_freeze` first, and the dialog asks before it sends `acceptFreeze`.
 */
const props = defineProps<{
  calendar: CalendarResponse
  /** Runs a change guarded by `If-Match` (`useCalendarChange`). */
  run: <T>(change: () => Promise<T>) => Promise<T>
  ifMatch: () => string
}>()

const { t } = useI18n()
const toast = useToast()
const groups = useGroups()

const me = 'me'
const roleKeys = ['admin', 'member', 'viewer'] as const
const fromGroup = computed(() => props.calendar.owner.type === 'group')
const targets = computed(() => [
  ...(fromGroup.value ? [{ value: me, label: t('calendarSettings.transfer.me') }] : []),
  ...(groups.data.value ?? [])
    .filter((g) => canEditGroup(asRole(g.myRole)) && g.id !== props.calendar.owner.id)
    .map((g) => ({ value: g.id, label: t('calendarSettings.create.inGroup', { group: g.name }) })),
])
const formerGroup = computed(
  () => groups.data.value?.find((g) => g.id === props.calendar.owner.id)?.name ?? '',
)
const levelOptions = computed(() =>
  roleDefaultLevels(props.calendar.myLevel).map((level) => ({
    value: level as string,
    label: t(`calendarSettings.levels.${level}.label`),
  })),
)

const open = ref(false)
const wouldFreeze = ref(false)
const initial = () => ({
  target: targets.value[0]?.value ?? '',
  admin: 'manage',
  member: 'contribute',
  viewer: 'read',
  keepGroupAccess: true,
})
const form = useForm(initial(), { errorMessage: (error) => calendarErrorMessage(t, error) })
const toGroup = computed(() => form.values.target !== me)

watch(open, (isOpen) => {
  if (!isOpen) return
  form.reset(initial())
  wouldFreeze.value = false
})
// Another owner has another plan: ask again.
watch(
  () => form.values.target,
  () => (wouldFreeze.value = false),
)

async function submit() {
  await form.submit(async (v) => {
    const { id, name } = props.calendar
    try {
      await props.run(() =>
        call(
          api.POST('/api/v1/calendars/{id}/transfer', {
            params: { path: { id }, header: { 'If-Match': props.ifMatch() } },
            body: {
              ...(v.target === me
                ? {}
                : {
                    groupId: v.target,
                    groupRoleDefaults: { admin: v.admin, member: v.member, viewer: v.viewer },
                  }),
              ...(fromGroup.value ? { keepGroupAccess: v.keepGroupAccess } : {}),
              ...(wouldFreeze.value ? { acceptFreeze: true } : {}),
            },
          }),
        ),
      )
    } catch (error) {
      if (!isApiError(error, 'transfer_would_freeze')) throw error
      wouldFreeze.value = true
      return
    }
    open.value = false
    toast.success(t('calendarSettings.transfer.done', { name }))
  })
}
</script>

<template>
  <SettingsCard
    :title="t('calendarSettings.transfer.title')"
    :description="t('calendarSettings.transfer.description')"
  >
    <p
      v-if="groups.isSuccess.value && targets.length === 0"
      class="text-sm text-on-surface-muted"
      data-testid="calendar-transfer-none"
    >
      {{ t('calendarSettings.transfer.noTargets') }}
    </p>
    <UiButton
      v-else
      variant="secondary"
      :disabled="targets.length === 0"
      data-testid="calendar-transfer"
      @click="open = true"
    >
      <ArrowRightLeft class="size-4" aria-hidden="true" />{{ t('calendarSettings.transfer.open') }}
    </UiButton>

    <UiDialog
      v-model:open="open"
      :title="t('calendarSettings.transfer.dialogTitle', { name: calendar.name })"
      :description="t('calendarSettings.transfer.dialogDescription')"
      :close-label="t('common.close')"
      testid="transfer-calendar-dialog"
    >
      <form
        id="transfer-calendar-form"
        class="flex flex-col gap-5"
        novalidate
        @submit.prevent="submit"
      >
        <FormAlert :message="form.formError.value" />
        <UiField :label="t('calendarSettings.transfer.to')" :errors="form.errors('target')">
          <UiSelect v-model="form.values.target" :options="targets" testid="transfer-target" />
        </UiField>
        <fieldset v-if="toGroup" class="flex flex-col gap-4">
          <legend class="mb-3 text-sm font-medium">
            {{ t('calendarSettings.permissions.roleDefaults') }}
          </legend>
          <UiField v-for="role in roleKeys" :key="role" :label="t(`groups.roles.${role}`)">
            <UiSelect
              v-model="form.values[role]"
              :options="levelOptions"
              :testid="`transfer-role-${role}`"
            />
          </UiField>
        </fieldset>
        <UiCheckbox
          v-if="fromGroup"
          v-model="form.values.keepGroupAccess"
          :label="t('calendarSettings.transfer.keepAccess', { group: formerGroup })"
          :description="t('calendarSettings.transfer.keepAccessHint')"
          data-testid="transfer-keep-access"
        />
        <UiAlert v-if="wouldFreeze" variant="warning" role="alert" data-testid="transfer-freeze">
          <template #icon><Snowflake aria-hidden="true" /></template>
          {{ t('calendarSettings.transfer.wouldFreeze') }}
        </UiAlert>
      </form>
      <template #footer>
        <UiButton variant="ghost" @click="open = false">{{ t('common.cancel') }}</UiButton>
        <UiButton
          type="submit"
          form="transfer-calendar-form"
          :loading="form.pending.value"
          data-testid="transfer-submit"
        >
          {{
            wouldFreeze
              ? t('calendarSettings.transfer.submitFreeze')
              : t('calendarSettings.transfer.submit')
          }}
        </UiButton>
      </template>
    </UiDialog>
  </SettingsCard>
</template>
