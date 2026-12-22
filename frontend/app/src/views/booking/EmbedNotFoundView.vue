<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { CalendarX } from '@lucide/vue'
import AuthHeading from '@/components/AuthHeading.vue'

/** Unknown embed address; without links, because embed pages never lead into the app. */
const { t } = useI18n()
</script>

<template>
  <AuthHeading :title="t('booking.notFoundTitle')" :description="t('booking.notFoundText')">
    <template #icon><CalendarX aria-hidden="true" /></template>
  </AuthHeading>
</template>
