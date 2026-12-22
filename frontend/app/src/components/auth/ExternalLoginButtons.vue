<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { UiButton } from '@scalenderplus/ui'
import ProviderLogo from '@/components/auth/ProviderLogo.vue'
import { externalLoginUrl, providerName } from '@/composables/externalLogin'

defineProps<{ providers: string[]; next?: string; remember?: boolean }>()
const { t } = useI18n()
</script>

<template>
  <UiButton
    v-for="provider in providers"
    :key="provider"
    as-child
    variant="secondary"
    size="lg"
    block
  >
    <a :href="externalLoginUrl(provider, { next, remember })" :data-testid="`login-${provider}`">
      <ProviderLogo :provider="provider" class="size-5" />
      {{ t('auth.external.continueWith', { provider: providerName(provider) }) }}
    </a>
  </UiButton>
</template>
