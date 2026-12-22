<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import { ShieldCheck } from '@lucide/vue'
import { UiButton, UiField, UiInput, UiSelect } from '@scalendarplus/ui'
import { api } from '@/api'
import AuthHeading from '@/components/AuthHeading.vue'
import FormAlert from '@/components/FormAlert.vue'
import { abuseReasons, type AbuseReason } from '@/composables/admin'
import { useForm, useValidators } from '@/composables/form'
import { call } from '@/lib/apiError'
import { errorMessage, isApiError } from '@/lib/errorMessages'

/** `/report-abuse`: anybody who got a share link can report it, without an account. */
const { t } = useI18n()
const rules = useValidators()
const route = useRoute()
const formRef = ref<HTMLFormElement>()
const sent = ref(false)
const reasons = computed(() =>
  abuseReasons.map((value) => ({ value, label: t(`abuse.reasons.${value}`) })),
)

const form = useForm(
  {
    // Pages that show a shared calendar link here with its address. It holds the link's secret, so
    // it comes in the fragment, which never reaches a server log.
    url: route.hash.startsWith('#url=') ? route.hash.slice(5) : '',
    reason: 'spam' as AbuseReason,
    details: '',
    email: '',
  },
  {
    formRef,
    validate: (v) => ({
      url: rules.required(v.url),
      email: v.email.trim() ? rules.email(v.email) : undefined,
    }),
    errorMessage: (error) =>
      isApiError(error, 'not_found') ? t('abuse.linkUnknown') : errorMessage(t, error),
  },
)

async function submit() {
  await form.submit(async (v) => {
    await call(
      api.POST('/api/v1/abuse-reports', {
        body: {
          url: v.url.trim(),
          reason: v.reason,
          details: v.details.trim() || null,
          email: v.email.trim() || null,
        },
      }),
    )
    sent.value = true
  })
}
</script>

<template>
  <div v-if="sent" data-testid="abuse-done" aria-live="polite">
    <AuthHeading :title="t('abuse.doneTitle')" :description="t('abuse.doneText')">
      <template #icon><ShieldCheck aria-hidden="true" /></template>
    </AuthHeading>
  </div>
  <div v-else>
    <AuthHeading :title="t('abuse.title')" :description="t('abuse.description')" />
    <form
      ref="formRef"
      class="flex flex-col gap-5"
      novalidate
      data-testid="abuse-form"
      @submit.prevent="submit"
    >
      <FormAlert :message="form.formError.value" />
      <UiField
        :label="t('abuse.url')"
        :hint="t('abuse.urlHint')"
        :errors="form.errors('url')"
        required
      >
        <UiInput
          v-model="form.values.url"
          name="url"
          inputmode="url"
          autocomplete="off"
          maxlength="2048"
          data-testid="abuse-url"
        />
      </UiField>
      <UiField :label="t('abuse.reason')" :errors="form.errors('reason')" required>
        <UiSelect v-model="form.values.reason" :options="reasons" testid="abuse-reason" />
      </UiField>
      <UiField id="abuse-details" :label="t('abuse.details')" :errors="form.errors('details')">
        <textarea
          id="abuse-details"
          v-model="form.values.details"
          rows="4"
          maxlength="2000"
          class="min-h-20 w-full rounded-lg border border-border-strong bg-surface-raised px-3 py-2 text-base text-on-surface shadow-xs placeholder:text-on-surface-muted hover:border-on-surface-muted focus:outline-2 focus:-outline-offset-1 focus:outline-focus sm:text-sm"
          data-testid="abuse-details"
        />
      </UiField>
      <UiField
        :label="t('abuse.email')"
        :hint="t('abuse.emailHint')"
        :errors="form.errors('email')"
      >
        <UiInput
          v-model="form.values.email"
          type="email"
          name="email"
          autocomplete="email"
          inputmode="email"
          data-testid="abuse-email"
        />
      </UiField>
      <UiButton
        type="submit"
        size="lg"
        block
        :loading="form.pending.value"
        data-testid="abuse-submit"
      >
        {{ t('abuse.submit') }}
      </UiButton>
    </form>
  </div>
</template>
