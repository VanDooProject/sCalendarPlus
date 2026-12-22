<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { UiButton, UiField, UiInput, UiSpinner, useToast } from '@scalenderplus/ui'
import FormAlert from '@/components/FormAlert.vue'
import { useAdminActions, usePlanGrants, type PlanGrantSubject } from '@/composables/admin'
import { useForm } from '@/composables/form'
import { errorMessage } from '@/lib/errorMessages'

/** Gives a user Pro or an organization Team without a subscription, such as for a customer who pays by invoice. */
const props = defineProps<{ subject: PlanGrantSubject }>()

const { t, locale } = useI18n()
const toast = useToast()
const grants = usePlanGrants(() => props.subject)
const { grantPlan, revokePlanGrant } = useAdminActions()
const plan = computed(() =>
  t(props.subject.type === 'user' ? 'paywall.planNames.pro' : 'paywall.planNames.team'),
)
const active = computed(() => grants.data.value?.items.find((g) => g.active))

const day = (value: string) =>
  new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium' }).format(new Date(value))
/** The date as `<input type="date">` takes it, in local time. */
function inputDay(value: Date) {
  const two = (n: number) => String(n).padStart(2, '0')
  return `${value.getFullYear()}-${two(value.getMonth() + 1)}-${two(value.getDate())}`
}

const editing = ref(false)
const formRef = ref<HTMLFormElement>()
const form = useForm({ endsAt: '', note: '' }, { formRef })
function edit() {
  const current = active.value
  form.values.endsAt = current?.endsAt ? inputDay(new Date(current.endsAt)) : ''
  form.values.note = current?.note ?? ''
  editing.value = true
}

async function submit() {
  // The last day counts in full.
  const done = await form.submit((v) =>
    grantPlan(
      props.subject,
      v.endsAt ? new Date(`${v.endsAt}T23:59:59`).toISOString() : null,
      v.note.trim(),
    ),
  )
  if (!done) return
  editing.value = false
  toast.success(t('admin.planGrants.given', { plan: plan.value }))
}

const revoking = ref(false)
const revokeError = ref<string | null>(null)
async function revoke(id: string) {
  revoking.value = true
  revokeError.value = null
  try {
    await revokePlanGrant(id)
    toast.success(t('admin.planGrants.revoked', { plan: plan.value }))
  } catch (error) {
    revokeError.value = errorMessage(t, error)
  } finally {
    revoking.value = false
  }
}
</script>

<template>
  <UiSpinner
    v-if="grants.isPending.value"
    class="mx-auto size-5 text-primary"
    :label="t('common.loading')"
  />
  <FormAlert v-else-if="!grants.data.value" :message="errorMessage(t, grants.error.value)" />
  <section
    v-else-if="grants.data.value.enabled"
    class="flex flex-col gap-3 border-t border-border pt-5 text-sm"
    :aria-label="t('admin.planGrants.title')"
    data-testid="plan-grants"
  >
    <h3 class="font-medium">{{ t('admin.planGrants.title') }}</h3>
    <p v-if="grants.data.value.subscribed" class="text-on-surface-muted">
      {{ t('admin.planGrants.subscribed') }}
    </p>
    <template v-else>
      <div v-if="active" data-testid="plan-grant-active">
        <p>
          {{
            active.endsAt
              ? t('admin.planGrants.until', { plan, when: day(active.endsAt) })
              : t('admin.planGrants.openEnded', { plan })
          }}
        </p>
        <p v-if="active.note" class="break-words text-on-surface-muted">{{ active.note }}</p>
      </div>
      <p v-else-if="!editing" class="text-on-surface-muted">
        {{ t('admin.planGrants.none', { plan }) }}
      </p>
      <FormAlert :message="revokeError" />
      <form
        v-if="editing"
        ref="formRef"
        class="flex flex-col gap-4"
        novalidate
        data-testid="plan-grant-form"
        @submit.prevent="submit"
      >
        <FormAlert :message="form.formError.value" />
        <UiField
          :label="t('admin.planGrants.endsAt')"
          :hint="t('admin.planGrants.endsAtHint')"
          :errors="form.errors('endsAt')"
        >
          <UiInput
            v-model="form.values.endsAt"
            type="date"
            :min="inputDay(new Date())"
            data-testid="plan-grant-ends-at"
          />
        </UiField>
        <UiField
          :label="t('admin.planGrants.note')"
          :hint="t('admin.planGrants.noteHint')"
          :errors="form.errors('note')"
        >
          <UiInput
            v-model="form.values.note"
            maxlength="500"
            autocomplete="off"
            data-testid="plan-grant-note"
          />
        </UiField>
        <div class="flex gap-2">
          <UiButton
            type="submit"
            size="sm"
            :loading="form.pending.value"
            data-testid="plan-grant-submit"
          >
            {{ t('admin.planGrants.save') }}
          </UiButton>
          <UiButton variant="ghost" size="sm" @click="editing = false">
            {{ t('common.cancel') }}
          </UiButton>
        </div>
      </form>
      <div v-else class="flex gap-2">
        <UiButton variant="secondary" size="sm" data-testid="plan-grant-edit" @click="edit">
          {{ active ? t('admin.planGrants.change') : t('admin.planGrants.give', { plan }) }}
        </UiButton>
        <UiButton
          v-if="active"
          variant="ghost"
          size="sm"
          :loading="revoking"
          data-testid="plan-grant-revoke"
          @click="revoke(active.id)"
        >
          {{ t('admin.planGrants.revoke') }}
        </UiButton>
      </div>
    </template>
  </section>
</template>
