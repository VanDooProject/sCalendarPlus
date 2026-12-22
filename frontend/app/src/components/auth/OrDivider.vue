<script setup lang="ts">
import { useI18n } from 'vue-i18n'

const { t } = useI18n()
</script>

<template>
  <p
    class="flex items-center gap-3 text-sm text-on-surface-muted before:h-px before:flex-1 before:bg-border after:h-px after:flex-1 after:bg-border"
  >
    {{ t('auth.login.or') }}
  </p>
</template>
