<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { UiButton, useToast } from '@scalenderplus/ui'
import AdminList from '@/components/admin/AdminList.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import {
  useAdminActions,
  useDateTime,
  useFeatureFlags,
  type FeatureFlag,
} from '@/composables/admin'
import { errorMessage } from '@/lib/errorMessages'

const { t } = useI18n()
const toast = useToast()
const dateTime = useDateTime()
const features = useFeatureFlags()
const { setFeature } = useAdminActions()
const busy = ref<string | null>(null)

const name = (feature: FeatureFlag) => t(`admin.features.names.${feature.key}`)

async function toggle(feature: FeatureFlag) {
  busy.value = feature.key
  try {
    await setFeature(feature.key, !feature.enabled)
  } catch (error) {
    toast.show({ variant: 'error', title: errorMessage(t, error) })
  } finally {
    busy.value = null
  }
}
</script>

<template>
  <SettingsCard :title="t('admin.features.title')" :description="t('admin.features.description')">
    <AdminList
      :pending="features.isPending.value"
      :error="features.error.value"
      :empty="false"
      empty-text=""
      testid="admin-features"
      @retry="features.refetch()"
    >
      <li
        v-for="feature in features.data.value"
        :key="feature.key"
        class="flex items-center gap-4 py-4 text-sm first:pt-0 last:pb-0"
      >
        <div class="flex min-w-0 flex-1 flex-col gap-0.5">
          <p class="font-medium">{{ name(feature) }}</p>
          <p class="text-on-surface-muted">{{ t(`admin.features.texts.${feature.key}`) }}</p>
          <p class="text-on-surface-muted" :data-testid="`feature-state-${feature.key}`">
            {{ t(feature.enabled ? 'admin.features.on' : 'admin.features.off') }}
            <template v-if="feature.locked"> · {{ t('admin.features.locked') }}</template>
            <template v-else-if="feature.updatedAt">
              · {{ t('admin.features.changed', { when: dateTime(feature.updatedAt) }) }}
            </template>
          </p>
        </div>
        <UiButton
          v-if="!feature.locked"
          :variant="feature.enabled ? 'secondary' : 'primary'"
          size="sm"
          :loading="busy === feature.key"
          :aria-label="
            t(feature.enabled ? 'admin.features.turnOffNamed' : 'admin.features.turnOnNamed', {
              name: name(feature),
            })
          "
          :data-testid="`feature-toggle-${feature.key}`"
          @click="toggle(feature)"
        >
          {{ t(feature.enabled ? 'admin.features.turnOff' : 'admin.features.turnOn') }}
        </UiButton>
      </li>
    </AdminList>
  </SettingsCard>
</template>
