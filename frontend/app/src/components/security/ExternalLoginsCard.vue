<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/vue-query'
import { UiAlert, UiButton, UiDialog, UiSpinner, useToast } from '@scalendarplus/ui'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import ReauthDialog, { type ReauthBody } from '@/components/ReauthDialog.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import ProviderLogo from '@/components/auth/ProviderLogo.vue'
import { useBrand } from '@/config'
import { externalLoginUrl, providerName, useExternalProviders } from '@/composables/externalLogin'
import { useEmailVerified, useSession } from '@/composables/session'
import { call } from '@/lib/apiError'
import { errorMessage } from '@/lib/errorMessages'

/** Google and Microsoft logins of the account. Absent on instances without them. */
const loginsKey = ['me', 'external-logins'] as const

const { t } = useI18n()
const brand = useBrand()
const route = useRoute()
const router = useRouter()
const toast = useToast()
const queryClient = useQueryClient()
const { user } = useSession()
const verified = useEmailVerified()
const configured = useExternalProviders()

const logins = useQuery({
  queryKey: loginsKey,
  queryFn: async () => (await call(api.GET('/api/v1/me/external-logins'))).data.items,
})
const refresh = () => queryClient.invalidateQueries({ queryKey: loginsKey })

const rows = computed(() => {
  const linked = logins.data.value ?? []
  const providers = new Set([...configured.value, ...linked.map((l) => l.provider)])
  return [...providers].sort().map((provider) => ({
    provider,
    name: providerName(provider),
    linked: linked.find((l) => l.provider === provider),
  }))
})

/** Back from the provider (`?link=`): the login is linked once the user confirms it. */
const linking = ref('')
const linkOpen = ref(false)
const linkFailed = ref(false)
onMounted(async () => {
  const { link, error, ...query } = route.query
  if (typeof link !== 'string') return
  linking.value = link
  linkFailed.value = error !== undefined
  linkOpen.value = !linkFailed.value
  await router.replace({ query })
})

async function link(body: ReauthBody) {
  await call(api.POST('/api/v1/me/external-logins', { body }))
  toast.success(t('settings.externalLogins.linked', { provider: providerName(linking.value) }))
  await refresh()
}

const removing = ref<string | null>(null)
const removeOpen = computed({
  get: () => removing.value !== null,
  set: (open: boolean) => {
    if (!open) removing.value = null
  },
})
const remove = useMutation({
  mutationFn: (provider: string) =>
    call(api.DELETE('/api/v1/me/external-logins/{provider}', { params: { path: { provider } } })),
  onSuccess: () => toast.success(t('settings.externalLogins.removed')),
  onSettled: () => {
    removing.value = null
    // Removing a login ends the other sessions.
    void queryClient.invalidateQueries({ queryKey: ['me', 'sessions'] })
    return refresh()
  },
})
</script>

<template>
  <SettingsCard
    v-if="rows.length"
    :title="t('settings.externalLogins.title')"
    :description="t('settings.externalLogins.description', { app: brand.name })"
    data-testid="external-logins"
  >
    <div v-if="logins.isPending.value" class="flex justify-center py-6">
      <UiSpinner class="size-6 text-primary" :label="t('common.loading')" />
    </div>
    <FormAlert v-else-if="logins.isError.value" :message="errorMessage(t, logins.error.value)" />
    <div v-else class="flex flex-col gap-5">
      <ul class="flex flex-col divide-y divide-border">
        <li
          v-for="row in rows"
          :key="row.provider"
          class="flex items-center gap-3 py-3 first:pt-0 last:pb-0"
          :data-testid="`external-login-${row.provider}`"
        >
          <ProviderLogo :provider="row.provider" class="size-5 shrink-0" />
          <div class="flex min-w-0 flex-1 flex-col gap-0.5">
            <p class="font-medium">{{ row.name }}</p>
            <p class="text-sm break-words text-on-surface-muted">
              {{
                row.linked
                  ? (row.linked.email ?? t('settings.externalLogins.connected'))
                  : t('settings.externalLogins.notConnected')
              }}
            </p>
          </div>
          <UiButton
            v-if="row.linked"
            variant="ghost"
            size="sm"
            :aria-label="t('settings.externalLogins.removeLabel', { provider: row.name })"
            :data-testid="`external-login-remove-${row.provider}`"
            @click="removing = row.provider"
          >
            {{ t('settings.externalLogins.remove') }}
          </UiButton>
          <UiButton v-else-if="verified" as-child variant="secondary" size="sm">
            <a
              :href="externalLoginUrl(row.provider, { link: true })"
              :aria-label="t('settings.externalLogins.connectLabel', { provider: row.name })"
              :data-testid="`external-login-connect-${row.provider}`"
            >
              {{ t('settings.externalLogins.connect') }}
            </a>
          </UiButton>
        </li>
      </ul>
      <UiAlert v-if="user && !verified" variant="warning">
        {{ t('settings.externalLogins.verifyFirst') }}
      </UiAlert>
      <FormAlert :message="linkFailed ? t('auth.external.cancelled') : null" />
    </div>
  </SettingsCard>

  <ReauthDialog
    v-model:open="linkOpen"
    :title="t('settings.externalLogins.linkTitle', { provider: providerName(linking) })"
    :description="t('settings.externalLogins.linkText', { provider: providerName(linking) })"
    :confirm-label="t('settings.externalLogins.connect')"
    testid="external-login-link-dialog"
    :action="link"
  />
  <UiDialog
    v-model:open="removeOpen"
    :title="
      t('settings.externalLogins.removeTitle', { provider: removing ? providerName(removing) : '' })
    "
    :description="t('settings.externalLogins.removeText')"
    :close-label="t('common.close')"
    testid="external-login-remove-dialog"
  >
    <template #footer>
      <UiButton variant="ghost" @click="removeOpen = false">{{ t('common.cancel') }}</UiButton>
      <UiButton
        variant="danger"
        :loading="remove.isPending.value"
        data-testid="external-login-remove-confirm"
        @click="removing && remove.mutate(removing)"
      >
        {{ t('settings.externalLogins.remove') }}
      </UiButton>
    </template>
  </UiDialog>
</template>
