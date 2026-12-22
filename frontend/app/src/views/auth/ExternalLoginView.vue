<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { useQueryClient } from '@tanstack/vue-query'
import { CircleAlert, MailCheck } from '@lucide/vue'
import { UiButton, UiCheckbox, UiSpinner } from '@scalenderplus/ui'
import { api } from '@/api'
import AuthHeading from '@/components/AuthHeading.vue'
import { useLocaleSwitch } from '@/composables/locale'
import { setSessionUser } from '@/composables/session'
import { useSignUpConsent } from '@/composables/signUpConsent'
import { call } from '@/lib/apiError'
import { errorMessage, isApiError } from '@/lib/errorMessages'
import { startOfflineAgenda } from '@/lib/offlineAgenda'
import { safeNext } from '@/lib/redirect'
import { browserTimeZone } from '@/lib/timeZones'
import { homeRoute } from '@/router'

/**
 * Where the browser arrives from Google or Microsoft (the api keeps who signed in there in a cookie), and from the
 * link in the confirmation email (`?token=`).
 */
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const queryClient = useQueryClient()
const { setLocale } = useLocaleSwitch()

const sentTo = ref<string | null>(null)
const failure = ref<string | null>(null)
/** The login is new here and the edition needs explicit consent before the api creates the account. */
const consent = useSignUpConsent()
const askConsent = ref(false)
const consented = ref(false)
const consentError = ref<string>()
const pending = ref(false)
const next = computed(() => safeNext(route.query.next))
const nextQuery = computed(() => (next.value ? { next: next.value } : {}))

function messageOf(error: unknown): string {
  if (isApiError(error, 'token_invalid')) return t('auth.external.expired')
  if (isApiError(error, 'email_disabled')) return t('auth.external.linkInSettings')
  if (isApiError(error, 'conflict')) return t('auth.external.otherLinked')
  return errorMessage(t, error)
}

async function finish(consentVersion?: string) {
  if (route.query.error) {
    failure.value = t('auth.external.cancelled')
    return
  }
  const rememberMe = route.query.remember === 'true'
  const body = {
    rememberMe,
    locale: locale.value,
    timeZone: browserTimeZone(),
    ...(consentVersion ? { consentVersion } : {}),
  }
  const token = route.query.token
  try {
    const { data } = await call(
      typeof token === 'string'
        ? api.POST('/api/v1/auth/external/confirm', { body: { ...body, token } })
        : api.POST('/api/v1/auth/external/complete', { body }),
    )
    if (data.confirmationSentTo) {
      sentTo.value = data.confirmationSentTo
    } else if (data.twoFactorRequired) {
      await router.replace({
        name: 'login',
        query: {
          ...nextQuery.value,
          step: 'second-factor',
          ...(rememberMe ? { remember: 'true' } : {}),
        },
      })
    } else if (data.user) {
      startOfflineAgenda(rememberMe)
      setSessionUser(queryClient, data.user, null)
      setLocale(data.user.locale)
      await router.replace(next.value ?? homeRoute)
    }
  } catch (error) {
    if (consent.value && !consentVersion && isApiError(error, 'consent_required')) {
      askConsent.value = true
      return
    }
    askConsent.value = false
    failure.value = messageOf(error)
  }
}

async function agree() {
  if (!consented.value) {
    consentError.value = t('auth.register.consentRequired')
    return
  }
  consentError.value = undefined
  pending.value = true
  await finish(consent.value?.version)
  pending.value = false
}

onMounted(() => finish())
</script>

<template>
  <div v-if="sentTo" data-testid="external-sent" aria-live="polite">
    <AuthHeading :title="t('auth.external.sentTitle')">
      <template #icon><MailCheck aria-hidden="true" /></template>
    </AuthHeading>
    <i18n-t
      keypath="auth.external.sentText"
      tag="p"
      scope="global"
      class="text-sm leading-relaxed text-on-surface-muted"
    >
      <template #email>
        <strong class="font-semibold break-all text-on-surface">{{ sentTo }}</strong>
      </template>
    </i18n-t>
  </div>

  <div v-else-if="failure" data-testid="external-failed" aria-live="polite">
    <AuthHeading :title="t('auth.external.failedTitle')" :description="failure">
      <template #icon><CircleAlert aria-hidden="true" /></template>
    </AuthHeading>
    <UiButton as-child size="lg" block>
      <RouterLink :to="{ name: 'login', query: nextQuery }" data-testid="external-to-login">
        {{ t('auth.backToLogin') }}
      </RouterLink>
    </UiButton>
  </div>

  <div v-else-if="askConsent && consent">
    <AuthHeading :title="t('auth.register.title')" :description="t('auth.external.consentText')" />
    <form
      class="flex flex-col gap-5"
      novalidate
      data-testid="external-consent-form"
      @submit.prevent="agree"
    >
      <UiCheckbox
        v-model="consented"
        :label="consent.label"
        :description="consent.description"
        :error="consentError"
        data-testid="external-consent"
      />
      <UiButton type="submit" size="lg" block :loading="pending">
        {{ t('auth.register.submit') }}
      </UiButton>
      <UiButton as-child variant="ghost" size="lg" block>
        <RouterLink :to="{ name: 'login', query: nextQuery }">{{
          t('auth.backToLogin')
        }}</RouterLink>
      </UiButton>
    </form>
  </div>

  <div v-else class="flex flex-col items-center gap-4 py-8 text-center">
    <UiSpinner class="size-8 text-primary" :label="t('auth.external.pending')" />
    <h1 class="text-lg font-semibold">{{ t('auth.external.pending') }}</h1>
  </div>
</template>
