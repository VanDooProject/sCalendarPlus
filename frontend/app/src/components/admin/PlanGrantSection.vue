<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { UiButton, UiField, UiInput, UiSpinner, useToast } from '@scalenderplus/ui'
import FormAlert from '@/components/FormAlert.vue'
import { useAdminActions, usePlanGrants, type PlanGrantSubject } from '@/composables/admin'
import { useForm } from '@/composables/form'
import { errorMessage } from '@/lib/errorMessages'

/**
 * Gives a user Pro or an organization Team without a subscription, such as for a customer who pays by invoice; with
 * `branding` the add-on for own branding, also in a custom size for resellers.
 */
const props = defineProps<{ subject: PlanGrantSubject; branding?: boolean }>()

const { t, locale } = useI18n()
const toast = useToast()
const grants = usePlanGrants(() => props.subject)
const { grantPlan, revokePlanGrant } = useAdminActions()
const id = (name: string) => `${props.branding ? 'branding' : 'plan'}-grant${name}`
const plan = computed(() =>
  props.branding
    ? t('branding.addOn.title')
    : t(props.subject.type === 'user' ? 'paywall.planNames.pro' : 'paywall.planNames.team'),
)
const title = computed(() =>
  t(props.branding ? 'admin.planGrants.brandingTitle' : 'admin.planGrants.title'),
)
const active = computed(() =>
  grants.data.value?.items.find((g) => g.active && (g.addOn === 'branding') === !!props.branding),
)
const subscribed = computed(() =>
  props.branding ? grants.data.value?.brandingSubscribed : grants.data.value?.subscribed,
)

const day = (value: string) =>
  new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium' }).format(new Date(value))
/** The date as `<input type="date">` takes it, in local time. */
function inputDay(value: Date) {
  const two = (n: number) => String(n).padStart(2, '0')
  return `${value.getFullYear()}-${two(value.getMonth() + 1)}-${two(value.getDate())}`
}

const editing = ref(false)
const formRef = ref<HTMLFormElement>()
const form = useForm({ endsAt: '', note: '', maxBrands: '', maxPagesPerBrand: '' }, { formRef })
function edit() {
  const current = active.value
  form.values.endsAt = current?.endsAt ? inputDay(new Date(current.endsAt)) : ''
  form.values.note = current?.note ?? ''
  form.values.maxBrands = String(current?.maxBrands ?? '')
  form.values.maxPagesPerBrand = String(current?.maxPagesPerBrand ?? '')
  editing.value = true
}

const amount = (value: string | number) => (value === '' ? null : Number(value))
async function submit() {
  // The last day counts in full.
  const done = await form.submit((v) =>
    grantPlan(
      props.subject,
      v.endsAt ? new Date(`${v.endsAt}T23:59:59`).toISOString() : null,
      v.note.trim(),
      props.branding
        ? { maxBrands: amount(v.maxBrands), maxPagesPerBrand: amount(v.maxPagesPerBrand) }
        : null,
    ),
  )
  if (!done) return
  editing.value = false
  toast.success(t('admin.planGrants.given', { plan: plan.value }))
}

const revoking = ref(false)
const revokeError = ref<string | null>(null)
async function revoke(grantId: string) {
  revoking.value = true
  revokeError.value = null
  try {
    await revokePlanGrant(grantId)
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
    :aria-label="title"
    :data-testid="id('s')"
  >
    <h3 class="font-medium">{{ title }}</h3>
    <p v-if="subscribed" class="text-on-surface-muted">
      {{ t(`admin.planGrants.${branding ? 'brandingSubscribed' : 'subscribed'}`) }}
    </p>
    <template v-else>
      <div v-if="active" :data-testid="id('-active')">
        <p>
          {{
            active.endsAt
              ? t('admin.planGrants.until', { plan, when: day(active.endsAt) })
              : t('admin.planGrants.openEnded', { plan })
          }}
        </p>
        <p v-if="active.maxBrands || active.maxPagesPerBrand">
          {{
            t('admin.planGrants.size', {
              brands: active.maxBrands ?? t('admin.planGrants.asPlan'),
              pages: active.maxPagesPerBrand ?? t('admin.planGrants.asPlan'),
            })
          }}
        </p>
        <p v-if="active.note" class="break-words text-on-surface-muted">{{ active.note }}</p>
      </div>
      <p v-else-if="!editing" class="text-on-surface-muted">
        {{ t(`admin.planGrants.${branding ? 'brandingNone' : 'none'}`, { plan }) }}
      </p>
      <FormAlert :message="revokeError" />
      <form
        v-if="editing"
        ref="formRef"
        class="flex flex-col gap-4"
        novalidate
        :data-testid="id('-form')"
        @submit.prevent="submit"
      >
        <FormAlert :message="form.formError.value" />
        <div v-if="branding" class="grid gap-4 sm:grid-cols-2">
          <UiField
            v-for="(max, field) in { maxBrands: 200, maxPagesPerBrand: 1000 }"
            :key="field"
            :label="t(`admin.planGrants.${field}`)"
            :hint="t('admin.planGrants.sizeHint')"
            :errors="form.errors(field)"
          >
            <UiInput
              v-model="form.values[field]"
              type="number"
              min="1"
              :max="max"
              :data-testid="id(`-${field}`)"
            />
          </UiField>
        </div>
        <UiField
          :label="t('admin.planGrants.endsAt')"
          :hint="t('admin.planGrants.endsAtHint')"
          :errors="form.errors('endsAt')"
        >
          <UiInput
            v-model="form.values.endsAt"
            type="date"
            :min="inputDay(new Date())"
            :data-testid="id('-ends-at')"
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
            :data-testid="id('-note')"
          />
        </UiField>
        <div class="flex gap-2">
          <UiButton
            type="submit"
            size="sm"
            :loading="form.pending.value"
            :data-testid="id('-submit')"
          >
            {{ t('admin.planGrants.save') }}
          </UiButton>
          <UiButton variant="ghost" size="sm" @click="editing = false">
            {{ t('common.cancel') }}
          </UiButton>
        </div>
      </form>
      <div v-else class="flex gap-2">
        <UiButton variant="secondary" size="sm" :data-testid="id('-edit')" @click="edit">
          {{ active ? t('admin.planGrants.change') : t('admin.planGrants.give', { plan }) }}
        </UiButton>
        <UiButton
          v-if="active"
          variant="ghost"
          size="sm"
          :loading="revoking"
          :data-testid="id('-revoke')"
          @click="revoke(active.id)"
        >
          {{ t('admin.planGrants.revoke') }}
        </UiButton>
      </div>
    </template>
  </section>
</template>
