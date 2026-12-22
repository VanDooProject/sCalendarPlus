<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  UiAlert,
  UiButton,
  UiDialog,
  UiField,
  UiInput,
  UiSpinner,
  useToast,
} from '@scalendarplus/ui'
import PlanGrantSection from '@/components/admin/PlanGrantSection.vue'
import FormAlert from '@/components/FormAlert.vue'
import { useAdminActions, useAdminUser, useDateTime } from '@/composables/admin'
import { useForm, useValidators } from '@/composables/form'
import { errorMessage } from '@/lib/errorMessages'

/** An account in the admin console: what it owns (numbers only), suspend and lift the suspension, a plan given by hand. */
const props = defineProps<{ userId: string }>()
const open = defineModel<boolean>('open', { required: true })

const { t, n } = useI18n()
const toast = useToast()
const rules = useValidators()
const dateTime = useDateTime()
const details = useAdminUser(() => props.userId)
const { suspend, unsuspend } = useAdminActions()
const user = computed(() => details.data.value?.user)

const formRef = ref<HTMLFormElement>()
const form = useForm(
  { reason: '' },
  {
    formRef,
    validate: (v) => ({ reason: user.value?.suspendedAt ? undefined : rules.required(v.reason) }),
  },
)

async function submit() {
  const target = user.value
  if (!target) return
  const lift = target.suspendedAt !== null
  const done = await form.submit((v) =>
    lift ? unsuspend(target.id) : suspend(target.id, v.reason.trim()),
  )
  if (!done) return
  open.value = false
  toast.success(
    t(lift ? 'admin.users.unsuspended' : 'admin.users.suspendedDone', { email: target.email }),
  )
}

const facts = computed(() => {
  const d = details.data.value
  if (!d) return []
  const yesNo = (value: boolean) => t(value ? 'admin.yes' : 'admin.no')
  return [
    [t('admin.users.plan'), d.plan],
    [t('admin.users.created'), dateTime(d.user.createdAt)],
    [t('admin.users.emailVerified'), yesNo(d.user.emailVerified)],
    [t('admin.users.twoFactor'), yesNo(d.user.twoFactorEnabled)],
    [t('admin.users.calendars'), n(d.calendars)],
    [t('admin.users.ownedGroups'), n(d.ownedGroups)],
    [t('admin.users.memberships'), n(d.memberships)],
    [t('admin.users.shareLinks'), n(d.activeShareLinks)],
  ]
})
</script>

<template>
  <UiDialog
    v-model:open="open"
    :title="user?.displayName ?? t('admin.users.details')"
    :description="user?.email"
    :close-label="t('common.close')"
    testid="admin-user-dialog"
  >
    <UiSpinner
      v-if="details.isPending.value"
      class="mx-auto size-6 text-primary"
      :label="t('common.loading')"
    />
    <FormAlert v-else-if="!user" :message="errorMessage(t, details.error.value)" />
    <div v-else class="flex flex-col gap-5">
      <dl class="grid grid-cols-2 gap-x-4 gap-y-3 text-sm" data-testid="admin-user-facts">
        <div v-for="[label, value] in facts" :key="label">
          <dt class="text-on-surface-muted">{{ label }}</dt>
          <dd class="font-medium break-words">{{ value }}</dd>
        </div>
      </dl>
      <PlanGrantSection :subject="{ type: 'user', id: user.id }" />
      <PlanGrantSection :subject="{ type: 'user', id: user.id }" branding />
      <form
        id="admin-user-form"
        ref="formRef"
        class="flex flex-col gap-5 border-t border-border pt-5"
        novalidate
        data-testid="admin-user-form"
        @submit.prevent="submit"
      >
        <FormAlert :message="form.formError.value" />
        <UiAlert v-if="user.suspendedAt" variant="warning" data-testid="admin-user-suspended">
          <p class="font-medium">
            {{ t('admin.users.suspendedSince', { when: dateTime(user.suspendedAt) }) }}
          </p>
          <p class="break-words">{{ user.suspensionReason }}</p>
        </UiAlert>
        <UiAlert v-else-if="user.isAdmin">{{ t('admin.users.isAdmin') }}</UiAlert>
        <UiField
          v-else
          :label="t('admin.users.reason')"
          :hint="t('admin.users.reasonHint')"
          :errors="form.errors('reason')"
          required
        >
          <UiInput
            v-model="form.values.reason"
            maxlength="500"
            autocomplete="off"
            data-testid="admin-suspend-reason"
          />
        </UiField>
      </form>
    </div>
    <template #footer>
      <UiButton variant="ghost" @click="open = false">{{ t('common.close') }}</UiButton>
      <UiButton
        v-if="user && !user.isAdmin"
        type="submit"
        form="admin-user-form"
        :variant="user.suspendedAt ? 'primary' : 'danger'"
        :loading="form.pending.value"
        data-testid="admin-user-submit"
      >
        {{ t(user.suspendedAt ? 'admin.users.unsuspend' : 'admin.users.suspend') }}
      </UiButton>
    </template>
  </UiDialog>
</template>
