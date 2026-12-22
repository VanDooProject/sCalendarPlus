<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { KeyRound, Plus, Trash2 } from '@lucide/vue'
import {
  UiAlert,
  UiButton,
  UiDialog,
  UiField,
  UiInput,
  UiSpinner,
  useToast,
} from '@scalendarplus/ui'
import { useBrand } from '@/config'
import CopyField from '@/components/caldav/CopyField.vue'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import TextLink from '@/components/TextLink.vue'
import {
  useAppPasswordActions,
  useAppPasswords,
  type AppPassword,
  type IssuedAppPassword,
} from '@/composables/appPasswords'
import { useFeedLabels } from '@/composables/feeds'
import { useSession } from '@/composables/session'
import { errorMessage } from '@/lib/errorMessages'

/**
 * Calendar apps that connect over CalDAV: the app passwords with the server address. A password is
 * shown once, together with the other two values the app asks for.
 */
const { t } = useI18n()
const toast = useToast()
const app = useBrand().name
const passwords = useAppPasswords()
const { create, revoke } = useAppPasswordActions()
const { formatDate, formatDateTime } = useFeedLabels()
const { user } = useSession()
const items = computed(() => passwords.data.value?.items ?? [])

const busy = ref(false)
const error = ref<string | null>(null)

const createOpen = ref(false)
const name = ref('')
const nameError = ref<string>()
const issued = ref<IssuedAppPassword | null>(null)
watch(createOpen, () => {
  // Opening starts over; closing forgets the secret.
  name.value = ''
  nameError.value = undefined
  issued.value = null
  error.value = null
})

async function submit() {
  nameError.value = name.value.trim() ? undefined : t('validation.required')
  if (nameError.value) return
  busy.value = true
  error.value = null
  try {
    issued.value = await create(name.value.trim())
  } catch (e) {
    error.value = errorMessage(t, e)
  } finally {
    busy.value = false
  }
}

const revoking = ref<AppPassword | null>(null)
const revokeOpen = ref(false)
function askRevoke(password: AppPassword) {
  revoking.value = password
  error.value = null
  revokeOpen.value = true
}

async function confirmRevoke() {
  const password = revoking.value
  if (!password) return
  busy.value = true
  error.value = null
  try {
    await revoke(password.id)
    revokeOpen.value = false
    toast.success(t('caldav.revoke.done', { name: password.name }))
  } catch (e) {
    error.value = errorMessage(t, e)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <SettingsCard
    :title="t('caldav.title')"
    :description="t('caldav.description', { app })"
    data-testid="app-passwords"
  >
    <div v-if="passwords.isPending.value" class="flex justify-center py-6">
      <UiSpinner class="size-6 text-primary" :label="t('common.loading')" />
    </div>
    <div v-else-if="passwords.isError.value" class="flex flex-col items-start gap-2">
      <FormAlert :message="errorMessage(t, passwords.error.value)" />
      <UiButton variant="secondary" size="sm" @click="passwords.refetch()">
        {{ t('common.retry') }}
      </UiButton>
    </div>
    <div v-else class="flex flex-col gap-4">
      <h3 class="text-sm font-medium">{{ t('caldav.listTitle') }}</h3>
      <p
        v-if="items.length === 0"
        class="text-sm text-on-surface-muted"
        data-testid="app-passwords-empty"
      >
        {{ t('caldav.empty') }}
      </p>
      <ul v-else class="flex flex-col divide-y divide-border" data-testid="app-passwords-list">
        <li
          v-for="password in items"
          :key="password.id"
          class="flex flex-wrap items-center gap-3 py-3 first:pt-0 last:pb-0"
          :data-testid="`app-password-${password.id}`"
        >
          <div class="flex min-w-0 flex-1 flex-col gap-1 text-sm">
            <p class="font-medium break-words">{{ password.name }}</p>
            <p class="text-on-surface-muted">
              {{
                password.lastUsedAt
                  ? t('caldav.lastUsed', { when: formatDateTime(password.lastUsedAt) })
                  : t('caldav.neverUsed')
              }}
              · {{ t('caldav.created', { when: formatDate(password.createdAt) }) }}
            </p>
          </div>
          <UiButton
            variant="ghost"
            size="sm"
            class="text-on-danger-soft"
            :aria-label="t('caldav.revoke.actionFor', { name: password.name })"
            :data-testid="`app-password-revoke-${password.id}`"
            @click="askRevoke(password)"
          >
            <Trash2 class="size-4" aria-hidden="true" />{{ t('caldav.revoke.action') }}
          </UiButton>
        </li>
      </ul>
      <p class="text-sm">
        <TextLink :to="{ name: 'help-calendar-apps', hash: '#help-caldav' }">
          {{ t('caldav.help') }}
        </TextLink>
      </p>
    </div>
    <template #footer>
      <UiButton data-testid="app-password-create" @click="createOpen = true">
        <Plus class="size-4" aria-hidden="true" />{{ t('caldav.create.action') }}
      </UiButton>
    </template>
  </SettingsCard>

  <UiDialog
    v-model:open="createOpen"
    :title="
      issued
        ? t('caldav.reveal.title', { name: issued.appPassword.name })
        : t('caldav.create.title')
    "
    :description="issued ? t('caldav.reveal.text') : t('caldav.create.description')"
    :close-label="t('common.close')"
    size="lg"
    testid="app-password-dialog"
  >
    <div v-if="issued" class="flex flex-col gap-4">
      <CopyField
        :label="t('caldav.server')"
        :value="passwords.data.value?.serverUrl ?? ''"
        testid="caldav-server"
      />
      <CopyField :label="t('caldav.user')" :value="user?.email ?? ''" testid="caldav-user" />
      <CopyField :label="t('caldav.password')" :value="issued.password" testid="caldav-password" />
      <UiAlert variant="warning">
        <template #icon><KeyRound aria-hidden="true" /></template>
        {{ t('caldav.reveal.once', { app }) }}
      </UiAlert>
    </div>
    <form
      v-else
      id="app-password-form"
      data-testid="app-password-form"
      class="flex flex-col gap-5"
      novalidate
      @submit.prevent="submit"
    >
      <FormAlert :message="error" />
      <UiField :label="t('caldav.create.name')" :errors="nameError" required>
        <UiInput
          v-model="name"
          maxlength="100"
          autocomplete="off"
          :placeholder="t('caldav.create.namePlaceholder')"
          data-testid="app-password-name"
        />
      </UiField>
    </form>
    <template #footer>
      <UiButton v-if="issued" data-testid="app-password-done" @click="createOpen = false">
        {{ t('caldav.reveal.done') }}
      </UiButton>
      <template v-else>
        <UiButton variant="ghost" @click="createOpen = false">{{ t('common.cancel') }}</UiButton>
        <UiButton
          type="submit"
          form="app-password-form"
          :loading="busy"
          data-testid="app-password-submit"
        >
          {{ t('caldav.create.submit') }}
        </UiButton>
      </template>
    </template>
  </UiDialog>

  <UiDialog
    v-model:open="revokeOpen"
    :title="t('caldav.revoke.title', { name: revoking?.name ?? '' })"
    :description="t('caldav.revoke.text')"
    :close-label="t('common.close')"
    testid="app-password-revoke-dialog"
  >
    <FormAlert :message="error" />
    <template #footer>
      <UiButton variant="ghost" @click="revokeOpen = false">{{ t('common.cancel') }}</UiButton>
      <UiButton
        variant="danger"
        :loading="busy"
        data-testid="app-password-revoke-submit"
        @click="confirmRevoke"
      >
        {{ t('caldav.revoke.action') }}
      </UiButton>
    </template>
  </UiDialog>
</template>
