<script setup lang="ts">
import { onScopeDispose, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { UiButton, UiField, UiInput } from '@scalendarplus/ui'
import AdminList from '@/components/admin/AdminList.vue'
import OrganizationDialog from '@/components/admin/OrganizationDialog.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import { useAdminOrganizations, useDateTime } from '@/composables/admin'

const { t } = useI18n()
const dateTime = useDateTime()

const input = ref('')
const search = ref('')
let timer: ReturnType<typeof setTimeout> | undefined
watch(input, (value) => {
  clearTimeout(timer)
  timer = setTimeout(() => (search.value = value.trim()), 250)
})
onScopeDispose(() => clearTimeout(timer))
const { query, items } = useAdminOrganizations(search)

const selected = ref<string | null>(null)
const open = ref(false)
function show(id: string) {
  selected.value = id
  open.value = true
}
</script>

<template>
  <SettingsCard
    :title="t('admin.organizations.title')"
    :description="t('admin.organizations.description')"
  >
    <div class="flex flex-col gap-4">
      <UiField :label="t('admin.organizations.search')">
        <UiInput
          v-model="input"
          type="search"
          autocomplete="off"
          data-testid="admin-organization-search"
        />
      </UiField>
      <AdminList
        :pending="query.isPending.value"
        :error="query.error.value"
        :empty="items.length === 0"
        :empty-text="t('admin.organizations.empty')"
        :has-more="query.hasNextPage.value"
        :loading-more="query.isFetchingNextPage.value"
        testid="admin-organizations"
        @retry="query.refetch()"
        @more="query.fetchNextPage()"
      >
        <li
          v-for="organization in items"
          :key="organization.id"
          class="flex items-center gap-4 py-3 text-sm first:pt-0 last:pb-0"
        >
          <div class="flex min-w-0 flex-1 flex-col gap-0.5">
            <p class="font-medium break-words">{{ organization.name }}</p>
            <p class="text-on-surface-muted">
              {{ t('admin.users.createdAt', { when: dateTime(organization.createdAt) }) }}
            </p>
          </div>
          <UiButton
            variant="secondary"
            size="sm"
            :aria-label="t('admin.organizations.detailsFor', { name: organization.name })"
            :data-testid="`admin-organization-${organization.id}`"
            @click="show(organization.id)"
          >
            {{ t('admin.users.details') }}
          </UiButton>
        </li>
      </AdminList>
    </div>
    <OrganizationDialog
      v-if="selected"
      :key="selected"
      v-model:open="open"
      :organization-id="selected"
    />
  </SettingsCard>
</template>
