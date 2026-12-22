<script setup lang="ts">
import { onScopeDispose, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { UiButton, UiCheckbox, UiField, UiInput } from '@scalenderplus/ui'
import AdminList from '@/components/admin/AdminList.vue'
import UserDialog from '@/components/admin/UserDialog.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import { useAdminUsers, useDateTime } from '@/composables/admin'

const { t } = useI18n()
const dateTime = useDateTime()

const input = ref('')
const search = ref('')
const suspended = ref(false)
let timer: ReturnType<typeof setTimeout> | undefined
watch(input, (value) => {
  clearTimeout(timer)
  timer = setTimeout(() => (search.value = value.trim()), 250)
})
onScopeDispose(() => clearTimeout(timer))
const { query, items } = useAdminUsers(search, suspended)

const selected = ref<string | null>(null)
const open = ref(false)
function show(id: string) {
  selected.value = id
  open.value = true
}
</script>

<template>
  <SettingsCard :title="t('admin.users.title')" :description="t('admin.users.description')">
    <div class="flex flex-col gap-4">
      <div class="flex flex-col gap-4 sm:flex-row sm:items-end">
        <UiField :label="t('admin.users.search')" class="flex-1">
          <UiInput
            v-model="input"
            type="search"
            autocomplete="off"
            data-testid="admin-user-search"
          />
        </UiField>
        <UiCheckbox
          v-model="suspended"
          :label="t('admin.users.onlySuspended')"
          class="sm:pb-2.5"
          data-testid="admin-only-suspended"
        />
      </div>
      <AdminList
        :pending="query.isPending.value"
        :error="query.error.value"
        :empty="items.length === 0"
        :empty-text="t('admin.users.empty')"
        :has-more="query.hasNextPage.value"
        :loading-more="query.isFetchingNextPage.value"
        testid="admin-users"
        @retry="query.refetch()"
        @more="query.fetchNextPage()"
      >
        <li
          v-for="user in items"
          :key="user.id"
          class="flex items-center gap-4 py-3 text-sm first:pt-0 last:pb-0"
        >
          <div class="flex min-w-0 flex-1 flex-col gap-0.5">
            <p class="flex flex-wrap items-center gap-2">
              <span class="font-medium break-words">{{ user.displayName }}</span>
              <span
                v-if="user.suspendedAt"
                class="rounded-full bg-warning-soft px-2 py-0.5 text-xs font-medium text-on-warning-soft"
              >
                {{ t('admin.users.suspendedBadge') }}
              </span>
              <span
                v-if="user.isAdmin"
                class="rounded-full bg-primary-soft px-2 py-0.5 text-xs font-medium text-on-primary-soft"
              >
                {{ t('admin.users.adminBadge') }}
              </span>
            </p>
            <p class="break-all text-on-surface-muted">{{ user.email }}</p>
            <p class="text-on-surface-muted">
              {{ t('admin.users.createdAt', { when: dateTime(user.createdAt) }) }}
            </p>
          </div>
          <UiButton
            variant="secondary"
            size="sm"
            :aria-label="t('admin.users.detailsFor', { email: user.email })"
            :data-testid="`admin-user-${user.id}`"
            @click="show(user.id)"
          >
            {{ t('admin.users.details') }}
          </UiButton>
        </li>
      </AdminList>
    </div>
    <UserDialog v-if="selected" :key="selected" v-model:open="open" :user-id="selected" />
  </SettingsCard>
</template>
