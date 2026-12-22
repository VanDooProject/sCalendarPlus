<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { UiButton, UiSpinner } from '@scalendarplus/ui'
import FormAlert from '@/components/FormAlert.vue'
import { errorMessage } from '@/lib/errorMessages'

/** Loading, error, empty and "load more" states around a list of the admin console. */
defineProps<{
  pending: boolean
  error: unknown
  empty: boolean
  emptyText: string
  hasMore?: boolean
  loadingMore?: boolean
  testid: string
}>()
defineEmits<{ retry: []; more: [] }>()
const { t } = useI18n()
</script>

<template>
  <div v-if="pending" class="flex justify-center py-6">
    <UiSpinner class="size-6 text-primary" :label="t('common.loading')" />
  </div>
  <div v-else-if="error" class="flex flex-col items-start gap-2">
    <FormAlert :message="errorMessage(t, error)" />
    <UiButton variant="secondary" size="sm" @click="$emit('retry')">
      {{ t('common.retry') }}
    </UiButton>
  </div>
  <p v-else-if="empty" class="py-4 text-sm text-on-surface-muted" :data-testid="`${testid}-empty`">
    {{ emptyText }}
  </p>
  <div v-else class="flex flex-col gap-4">
    <ul class="flex flex-col divide-y divide-border" :data-testid="testid">
      <slot />
    </ul>
    <UiButton
      v-if="hasMore"
      variant="secondary"
      size="sm"
      class="self-center"
      :loading="loadingMore"
      :data-testid="`${testid}-more`"
      @click="$emit('more')"
    >
      {{ t('admin.loadMore') }}
    </UiButton>
  </div>
</template>
