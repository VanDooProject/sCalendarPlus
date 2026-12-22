<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useMutation, useQuery, useQueryClient } from '@tanstack/vue-query'
import { KeyRound } from '@lucide/vue'
import { UiAlert, UiButton, UiDialog, UiSpinner, useToast } from '@scalendarplus/ui'
import type { PasskeyResponse } from '@scalendarplus/api-client'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import ReauthDialog, { type ReauthBody } from '@/components/ReauthDialog.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import { useDeviceName } from '@/composables/device'
import { useEmailVerified, useSession } from '@/composables/session'
import { call } from '@/lib/apiError'
import { errorMessage } from '@/lib/errorMessages'
import {
  createPasskey,
  PasskeyCancelledError,
  PasskeyExistsError,
  passkeysSupported,
} from '@/lib/passkeys'

const passkeysKey = ['me', 'passkeys'] as const

const { t, locale } = useI18n()
const toast = useToast()
const queryClient = useQueryClient()
const { user } = useSession()
const verified = useEmailVerified()
const deviceName = useDeviceName()
const supported = passkeysSupported()

const passkeys = useQuery({
  queryKey: passkeysKey,
  queryFn: async () => (await call(api.GET('/api/v1/me/passkeys'))).data.items,
})
const refresh = () => queryClient.invalidateQueries({ queryKey: passkeysKey })

const date = computed(
  () =>
    new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium', timeZone: user.value?.timeZone }),
)

const addOpen = ref(false)
const addError = ref<string | null>(null)
const removing = ref<PasskeyResponse | null>(null)
const removeOpen = computed({
  get: () => removing.value !== null,
  set: (open: boolean) => {
    if (!open) removing.value = null
  },
})

/** Wrong passwords stay in the dialog; what happens in the browser's passkey dialog is shown in the card. */
async function add(body: ReauthBody) {
  addError.value = null
  const { data } = await call(api.POST('/api/v1/me/passkeys/options', { body }))
  try {
    const credential = await createPasskey(data.options)
    await call(
      api.POST('/api/v1/me/passkeys', {
        body: { credential, name: deviceName(navigator.userAgent) },
      }),
    )
    toast.success(t('settings.passkeys.added'))
    await refresh()
  } catch (error) {
    if (error instanceof PasskeyCancelledError) return
    addError.value =
      error instanceof PasskeyExistsError ? t('settings.passkeys.exists') : errorMessage(t, error)
  }
}

const remove = useMutation({
  mutationFn: (passkey: PasskeyResponse) =>
    call(api.DELETE('/api/v1/me/passkeys/{id}', { params: { path: { id: passkey.id } } })),
  onSuccess: () => {
    removing.value = null
    toast.success(t('settings.passkeys.removed'))
  },
  onSettled: refresh,
})
</script>

<template>
  <SettingsCard
    :title="t('settings.passkeys.title')"
    :description="t('settings.passkeys.description')"
  >
    <div v-if="passkeys.isPending.value" class="flex justify-center py-6">
      <UiSpinner class="size-6 text-primary" :label="t('common.loading')" />
    </div>
    <FormAlert
      v-else-if="passkeys.isError.value"
      :message="errorMessage(t, passkeys.error.value)"
    />
    <div v-else class="flex flex-col gap-5">
      <ul
        v-if="passkeys.data.value?.length"
        class="flex flex-col divide-y divide-border"
        data-testid="passkey-list"
      >
        <li
          v-for="passkey in passkeys.data.value"
          :key="passkey.id"
          class="flex items-center gap-3 py-3 first:pt-0 last:pb-0"
          data-testid="passkey"
        >
          <KeyRound class="size-5 shrink-0 text-on-surface-muted" aria-hidden="true" />
          <div class="flex min-w-0 flex-1 flex-col gap-0.5">
            <p class="font-medium break-words">{{ passkey.name }}</p>
            <p class="text-sm text-on-surface-muted">
              {{
                t('settings.passkeys.addedOn', { date: date.format(new Date(passkey.createdAt)) })
              }}
              <template v-if="passkey.synced"> · {{ t('settings.passkeys.synced') }}</template>
            </p>
          </div>
          <UiButton
            variant="ghost"
            size="sm"
            :aria-label="t('settings.passkeys.removeLabel', { name: passkey.name })"
            data-testid="passkey-remove"
            @click="removing = passkey"
          >
            {{ t('settings.passkeys.remove') }}
          </UiButton>
        </li>
      </ul>
      <p v-else class="text-sm text-on-surface-muted">{{ t('settings.passkeys.none') }}</p>
      <UiAlert v-if="!supported" variant="warning">
        {{ t('settings.passkeys.unsupported') }}
      </UiAlert>
      <UiAlert v-else-if="user && !verified" variant="warning">
        {{ t('settings.passkeys.verifyFirst') }}
      </UiAlert>
      <FormAlert :message="addError" />
      <UiButton
        class="self-start"
        variant="secondary"
        :disabled="!supported || (!!user && !verified)"
        data-testid="passkey-add"
        @click="addOpen = true"
      >
        {{ t('settings.passkeys.add') }}
      </UiButton>
    </div>
  </SettingsCard>

  <ReauthDialog
    v-model:open="addOpen"
    :title="t('settings.passkeys.addTitle')"
    :description="t('settings.passkeys.addText')"
    :confirm-label="t('settings.passkeys.continue')"
    testid="passkey-add-dialog"
    :action="add"
  />
  <UiDialog
    v-model:open="removeOpen"
    :title="t('settings.passkeys.removeTitle', { name: removing?.name ?? '' })"
    :description="t('settings.passkeys.removeText')"
    :close-label="t('common.close')"
    testid="passkey-remove-dialog"
  >
    <template #footer>
      <UiButton variant="ghost" @click="removeOpen = false">{{ t('common.cancel') }}</UiButton>
      <UiButton
        variant="danger"
        :loading="remove.isPending.value"
        data-testid="passkey-remove-confirm"
        @click="removing && remove.mutate(removing)"
      >
        {{ t('settings.passkeys.remove') }}
      </UiButton>
    </template>
  </UiDialog>
</template>
