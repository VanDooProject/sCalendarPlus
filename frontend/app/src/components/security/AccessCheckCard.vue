<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { UiButton } from '@scalenderplus/ui'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import TextLink from '@/components/TextLink.vue'
import { useFeedTokens } from '@/composables/feeds'
import { useSignedInDevices } from '@/composables/signedInDevices'
import { errorMessage } from '@/lib/errorMessages'

/**
 * What to do after a breakup or a lost device, in one place at the top of the settings
 * (`edition.features.accessCheck`, docs/product/editions.md §6.1). The details are on the pages linked here.
 */
const { t } = useI18n()
const { sessions, others, revokeOthers } = useSignedInDevices()
const feeds = useFeedTokens()

const error = computed(
  () => revokeOthers.error.value ?? sessions.error.value ?? feeds.error.value ?? null,
)
</script>

<template>
  <SettingsCard
    :title="t('settings.accessCheck.title')"
    :description="t('settings.accessCheck.description')"
    data-testid="access-check"
  >
    <FormAlert v-if="error" class="mb-4" :message="errorMessage(t, error)" />
    <ul class="flex flex-col divide-y divide-border">
      <li
        v-if="sessions.data.value"
        class="flex flex-col gap-2 pb-4 sm:flex-row sm:items-center sm:justify-between"
      >
        <span class="text-sm" data-testid="access-check-devices">
          {{ t('settings.accessCheck.devices', others.length) }}
        </span>
        <UiButton
          v-if="others.length"
          variant="secondary"
          size="sm"
          :loading="revokeOthers.isPending.value"
          data-testid="access-check-sign-out"
          @click="revokeOthers.mutate()"
        >
          {{ t('settings.sessions.revokeOthers') }}
        </UiButton>
      </li>
      <li
        v-if="feeds.data.value"
        class="flex flex-col gap-2 py-4 sm:flex-row sm:items-center sm:justify-between"
      >
        <span class="text-sm" data-testid="access-check-feeds">
          {{ t('settings.accessCheck.feeds', feeds.data.value.length) }}
        </span>
        <UiButton v-if="feeds.data.value.length" as-child variant="secondary" size="sm">
          <RouterLink
            :to="{ name: 'settings-feeds', query: { replace: 'all' } }"
            data-testid="access-check-replace"
          >
            {{ t('feeds.rotateAll.action') }}
          </RouterLink>
        </UiButton>
      </li>
      <li class="pt-4 text-sm">
        <i18n-t keypath="settings.accessCheck.more" tag="span" scope="global">
          <template #apps>
            <TextLink :to="{ name: 'settings-feeds' }">{{
              t('settings.accessCheck.apps')
            }}</TextLink>
          </template>
          <template #tokens>
            <TextLink :to="{ name: 'settings-api-tokens' }">{{ t('apiTokens.title') }}</TextLink>
          </template>
        </i18n-t>
      </li>
    </ul>
  </SettingsCard>
</template>
