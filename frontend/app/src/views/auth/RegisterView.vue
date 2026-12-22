<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import { MailCheck } from '@lucide/vue'
import { UiButton, UiCheckbox, UiField, UiInput } from '@scalenderplus/ui'
import { edition } from '@edition'
import { api } from '@/api'
import AuthHeading from '@/components/AuthHeading.vue'
import FormAlert from '@/components/FormAlert.vue'
import LegalLink from '@/components/LegalLink.vue'
import PasswordInput from '@/components/PasswordInput.vue'
import TextLink from '@/components/TextLink.vue'
import { useForm, useValidators } from '@/composables/form'
import { call } from '@/lib/apiError'
import { safeNext } from '@/lib/redirect'
import { browserTimeZone } from '@/lib/timeZones'
import { useConfig } from '@/config'

const { t, locale } = useI18n()
const route = useRoute()
const rules = useValidators()
/** Without email on the instance the account is usable right away: no confirmation step. */
const { emailEnabled, brand } = useConfig()
const formRef = ref<HTMLFormElement>()
/** The address the confirmation went to; set once the api accepted the registration. */
const sentTo = ref<string | null>(null)

/** The edition's explicit consent (its own, unticked checkbox), in the current language. */
const consent = edition.signUpConsent
const consentText = computed(() => {
  if (!consent) return null
  const { label, description } = consent.text[locale.value === 'de' ? 'de' : 'en']
  const named = (text: string) => text.replaceAll('{app}', brand.name)
  return { label: named(label), description: named(description) }
})

const next = computed(() => safeNext(route.query.next))
/** Signing up from an invitation: say how joining continues after confirming. */
const fromInvite = computed(() => next.value?.startsWith('/invite') ?? false)
const loginLink = computed(() => ({ name: 'login', query: next.value ? { next: next.value } : {} }))

const form = useForm(
  { displayName: '', email: '', password: '', consentVersion: false },
  {
    formRef,
    validate: (v) => ({
      displayName: rules.required(v.displayName),
      email: rules.email(v.email),
      password: rules.password(v.password),
      consentVersion: consent && !v.consentVersion ? t('auth.register.consentRequired') : '',
    }),
  },
)

async function submit() {
  await form.submit(async (v) => {
    // Always 202 (no account enumeration) and never signs in: the user confirms, then logs in.
    await call(
      api.POST('/api/v1/auth/register', {
        body: {
          displayName: v.displayName.trim(),
          email: v.email.trim(),
          password: v.password,
          locale: locale.value,
          timeZone: browserTimeZone(),
          ...(consent ? { consentVersion: consent.version } : {}),
        },
      }),
    )
    sentTo.value = v.email.trim()
  })
}
</script>

<template>
  <div v-if="sentTo" data-testid="register-done" aria-live="polite">
    <AuthHeading
      :title="emailEnabled ? t('auth.register.doneTitle') : t('auth.register.doneNoEmailTitle')"
    >
      <template #icon><MailCheck aria-hidden="true" /></template>
    </AuthHeading>
    <div class="flex flex-col gap-4 text-sm leading-relaxed text-on-surface-muted">
      <i18n-t
        :keypath="emailEnabled ? 'auth.register.doneText' : 'auth.register.doneNoEmailText'"
        tag="p"
        scope="global"
      >
        <template #email>
          <strong class="font-semibold break-all text-on-surface">{{ sentTo }}</strong>
        </template>
      </i18n-t>
      <p v-if="fromInvite" data-testid="register-invite-hint">
        {{ emailEnabled ? t('invite.afterSignUp') : t('invite.afterSignUpNoEmail') }}
      </p>
      <p v-if="emailEnabled">{{ t('auth.register.doneHint') }}</p>
    </div>
    <UiButton as-child size="lg" block class="mt-6">
      <RouterLink :to="loginLink" data-testid="register-to-login">
        {{ t('auth.register.toLogin') }}
      </RouterLink>
    </UiButton>
  </div>

  <div v-else>
    <AuthHeading :title="t('auth.register.title')" :description="t('auth.register.description')" />
    <form
      ref="formRef"
      class="flex flex-col gap-5"
      novalidate
      data-testid="register-form"
      @submit.prevent="submit"
    >
      <FormAlert :message="form.formError.value" />
      <UiField :label="t('auth.displayName')" :errors="form.errors('displayName')" required>
        <UiInput
          v-model="form.values.displayName"
          name="displayName"
          autocomplete="name"
          maxlength="100"
          data-testid="register-name"
        />
      </UiField>
      <UiField :label="t('auth.email')" :errors="form.errors('email')" required>
        <UiInput
          v-model="form.values.email"
          type="email"
          name="email"
          autocomplete="email"
          inputmode="email"
          data-testid="register-email"
        />
      </UiField>
      <UiField
        :label="t('auth.password')"
        :hint="t('auth.passwordHint', { min: 10 })"
        :errors="form.errors('password')"
        required
      >
        <PasswordInput
          v-model="form.values.password"
          name="password"
          autocomplete="new-password"
          data-testid="register-password"
        />
      </UiField>
      <UiCheckbox
        v-if="consentText"
        v-model="form.values.consentVersion"
        :label="consentText.label"
        :description="consentText.description"
        :error="form.errors('consentVersion')[0]"
        data-testid="register-consent"
      />
      <i18n-t
        keypath="legal.agreement"
        tag="p"
        scope="global"
        class="text-xs leading-relaxed text-on-surface-muted"
        data-testid="register-legal"
      >
        <template #terms>
          <LegalLink doc="terms" class="font-medium text-primary" data-testid="register-terms">{{
            t('legal.termsLink')
          }}</LegalLink>
        </template>
        <template #privacy>
          <LegalLink
            doc="privacy"
            class="font-medium text-primary"
            data-testid="register-privacy"
            >{{ t('legal.privacyLink') }}</LegalLink
          >
        </template>
      </i18n-t>
      <UiButton
        type="submit"
        size="lg"
        block
        :loading="form.pending.value"
        data-testid="register-submit"
      >
        {{ t('auth.register.submit') }}
      </UiButton>
    </form>
    <p class="mt-6 text-center text-sm text-on-surface-muted">
      {{ t('auth.register.haveAccount') }}
      <TextLink :to="loginLink">{{ t('auth.register.login') }}</TextLink>
    </p>
  </div>
</template>
