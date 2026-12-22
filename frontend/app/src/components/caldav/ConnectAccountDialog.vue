<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { UiButton, UiDialog, UiField, UiInput, UiSelect } from '@scalenderplus/ui'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import {
  caldavProviders,
  caldavReasonKey,
  type CalDavAccount,
  type CalDavProvider,
} from '@/composables/caldavAccounts'
import { call } from '@/lib/apiError'
import { errorMessage, isApiError } from '@/lib/errorMessages'

/** Connects an account, or replaces the password of `account`. The server checks the sign-in before it is stored. */
const props = defineProps<{ account?: CalDavAccount | null }>()
const open = defineModel<boolean>('open', { required: true })
const emit = defineEmits<{ saved: [account: CalDavAccount] }>()

const { t } = useI18n()
const provider = ref<CalDavProvider>('zoho')
const serverUrl = ref('')
const username = ref('')
const password = ref('')
const checked = ref(false)
const busy = ref(false)
const error = ref<string | null>(null)

const providerOptions = computed(() =>
  caldavProviders.map(({ value }) => ({ value, label: t(`caldavAccounts.providers.${value}`) })),
)
watch(provider, (value) => {
  serverUrl.value = caldavProviders.find((p) => p.value === value)?.url ?? ''
})
watch(
  open,
  () => {
    provider.value = 'zoho'
    serverUrl.value = caldavProviders[0].url
    username.value = props.account?.username ?? ''
    password.value = '' // also when closing: do not keep it
    checked.value = false
    error.value = null
  },
  { immediate: true },
)

const missing = (value: string) =>
  checked.value && !value.trim() ? t('validation.required') : undefined

async function submit() {
  checked.value = true
  if (!password.value || (!props.account && !(serverUrl.value.trim() && username.value.trim())))
    return
  busy.value = true
  error.value = null
  try {
    const { data } = props.account
      ? await call(
          api.PATCH('/api/v1/caldav-connections/{id}', {
            params: { path: { id: props.account.id } },
            body: { password: password.value },
          }),
        )
      : await call(
          api.POST('/api/v1/caldav-connections', {
            body: {
              ...(provider.value === 'other'
                ? {}
                : { name: t(`caldavAccounts.providers.${provider.value}`) }),
              serverUrl: serverUrl.value.trim(),
              username: username.value.trim(),
              password: password.value,
            },
          }),
        )
    open.value = false
    emit('saved', data)
  } catch (e) {
    error.value = isApiError(e, 'caldav_failed')
      ? t('caldavAccounts.errors.failed', {
          reason: t(caldavReasonKey((e.problem as { reason?: unknown }).reason)),
        })
      : isApiError(e, 'validation_failed')
        ? t('caldavAccounts.errors.address')
        : isApiError(e, 'conflict')
          ? t('caldavAccounts.errors.exists')
          : errorMessage(t, e)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <UiDialog
    v-model:open="open"
    :title="
      account
        ? t('caldavAccounts.password.title', { name: account.name })
        : t('caldavAccounts.connect.title')
    "
    :description="
      account ? t('caldavAccounts.password.text') : t('caldavAccounts.connect.description')
    "
    :close-label="t('common.close')"
    testid="caldav-connect-dialog"
  >
    <form
      id="caldav-connect-form"
      data-testid="caldav-connect-form"
      class="flex flex-col gap-5"
      novalidate
      @submit.prevent="submit"
    >
      <FormAlert :message="error" />
      <template v-if="!account">
        <UiField :label="t('caldavAccounts.connect.provider')">
          <UiSelect v-model="provider" :options="providerOptions" testid="caldav-provider" />
        </UiField>
        <UiField
          :label="t('caldavAccounts.connect.server')"
          :hint="t(`caldavAccounts.serverHints.${provider}`)"
          :errors="missing(serverUrl)"
          required
        >
          <UiInput
            v-model="serverUrl"
            type="url"
            maxlength="2000"
            autocomplete="off"
            placeholder="https://"
            data-testid="caldav-server-url"
          />
        </UiField>
        <UiField
          :label="t('caldavAccounts.connect.username')"
          :hint="t('caldavAccounts.connect.usernameHint')"
          :errors="missing(username)"
          required
        >
          <UiInput
            v-model="username"
            maxlength="320"
            autocomplete="off"
            data-testid="caldav-username"
          />
        </UiField>
      </template>
      <UiField
        :label="t('caldavAccounts.connect.password')"
        :hint="t('caldavAccounts.connect.passwordHint')"
        :errors="missing(password)"
        required
      >
        <UiInput
          v-model="password"
          type="password"
          maxlength="500"
          autocomplete="off"
          data-testid="caldav-account-password"
        />
      </UiField>
    </form>
    <template #footer>
      <UiButton variant="ghost" @click="open = false">{{ t('common.cancel') }}</UiButton>
      <UiButton
        type="submit"
        form="caldav-connect-form"
        :loading="busy"
        data-testid="caldav-connect-submit"
      >
        {{ account ? t('caldavAccounts.password.submit') : t('caldavAccounts.connect.submit') }}
      </UiButton>
    </template>
  </UiDialog>
</template>
