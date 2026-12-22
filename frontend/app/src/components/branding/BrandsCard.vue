<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQueryClient } from '@tanstack/vue-query'
import { Palette, Pencil, Plus, Trash2 } from '@lucide/vue'
import { UiAlert, UiButton, UiSpinner, useToast } from '@scalendarplus/ui'
import { api } from '@/api'
import ConfirmDialog from '@/components/ConfirmDialog.vue'
import EmptyState from '@/components/EmptyState.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import BrandDialog from '@/components/branding/BrandDialog.vue'
import { loadBrand, refreshBrands, useBrands, type Brand } from '@/composables/brands'
import { call } from '@/lib/apiError'
import { errorMessage } from '@/lib/errorMessages'

/** The brands of a user (`null`) or an organization. */
const props = defineProps<{ organizationId: string | null }>()
const { t } = useI18n()
const toast = useToast()
const queryClient = useQueryClient()
const query = useBrands(() => props.organizationId)
const list = computed(() => query.data.value ?? null)
const full = computed(
  () => list.value?.maxBrands != null && list.value.items.length >= list.value.maxBrands,
)

function usage(brand: Brand) {
  const count = list.value?.pagesByBrand[brand.id] ?? 0
  const max = list.value?.maxPagesPerBrand
  return max == null ? t('branding.pages', count) : t('branding.pagesOf', { count, max })
}

const editing = ref<Brand | null>(null)
const editOpen = ref(false)
function edit(brand: Brand | null) {
  editing.value = brand
  editOpen.value = true
}

const deleting = ref<Brand | null>(null)
const deleteOpen = ref(false)
function askDelete(brand: Brand) {
  deleting.value = brand
  deleteOpen.value = true
}
async function remove() {
  const { id } = deleting.value!
  const { etag } = await loadBrand(id)
  await call(
    api.DELETE('/api/v1/brands/{id}', { params: { path: { id }, header: { 'If-Match': etag } } }),
  )
  await refreshBrands(queryClient)
  toast.success(t('branding.deleted'))
}
</script>

<template>
  <SettingsCard :title="t('branding.title')" :description="t('branding.description')">
    <div v-if="query.isPending.value" class="flex justify-center py-6">
      <UiSpinner :label="t('common.loading')" />
    </div>
    <div v-else-if="!list" class="flex flex-col items-start gap-3 text-sm" role="alert">
      <p>{{ errorMessage(t, query.error.value) }}</p>
      <UiButton variant="secondary" size="sm" @click="query.refetch()">
        {{ t('common.retry') }}
      </UiButton>
    </div>
    <div v-else class="flex flex-col gap-4">
      <UiAlert v-if="!list.active" data-testid="branding-inactive">
        {{ t('branding.inactive') }}
        <RouterLink
          v-if="organizationId === null"
          :to="{ name: 'settings-billing' }"
          class="font-medium underline underline-offset-2"
          >{{ t('settings.billing.title') }}</RouterLink
        >
      </UiAlert>
      <EmptyState
        v-if="list.items.length === 0"
        :title="t('branding.emptyTitle')"
        :description="t('branding.emptyText')"
      >
        <template #icon><Palette aria-hidden="true" /></template>
      </EmptyState>
      <ul v-else class="flex flex-col gap-2" data-testid="brand-list">
        <li
          v-for="brand in list.items"
          :key="brand.id"
          class="flex items-center gap-3 rounded-xl border border-border p-4 text-sm"
        >
          <img
            v-if="brand.logoUrl"
            :src="brand.logoUrl"
            alt=""
            class="h-8 w-auto max-w-20 shrink-0 object-contain"
          />
          <span
            v-else
            class="size-8 shrink-0 rounded-lg border border-border bg-primary"
            :style="brand.color ? { backgroundColor: brand.color } : undefined"
            aria-hidden="true"
          />
          <span class="flex min-w-0 flex-1 flex-col gap-0.5">
            <span class="truncate font-semibold">{{ brand.name }}</span>
            <span class="text-on-surface-muted">{{ usage(brand) }}</span>
          </span>
          <UiButton
            variant="ghost"
            size="icon"
            :aria-label="t('branding.editOne', { name: brand.name })"
            :data-testid="`brand-edit-${brand.id}`"
            @click="edit(brand)"
          >
            <Pencil class="size-4" aria-hidden="true" />
          </UiButton>
          <UiButton
            variant="ghost"
            size="icon"
            :aria-label="t('branding.deleteOne', { name: brand.name })"
            :data-testid="`brand-delete-${brand.id}`"
            @click="askDelete(brand)"
          >
            <Trash2 class="size-4" aria-hidden="true" />
          </UiButton>
        </li>
      </ul>
      <p v-if="full" class="text-sm text-on-surface-muted" data-testid="brand-limit">
        {{ t('branding.limitReached') }}
      </p>
    </div>
    <template v-if="list" #footer>
      <UiButton :disabled="full" data-testid="brand-new" @click="edit(null)">
        <Plus class="size-4" aria-hidden="true" />{{ t('branding.new') }}
      </UiButton>
    </template>
  </SettingsCard>
  <BrandDialog v-model:open="editOpen" :brand="editing" :organization-id="organizationId" />
  <ConfirmDialog
    v-model:open="deleteOpen"
    :title="t('branding.deleteTitle', { name: deleting?.name ?? '' })"
    :description="t('branding.deleteText')"
    :submit-label="t('branding.delete')"
    :action="remove"
    :error-message="(e) => errorMessage(t, e)"
  />
</template>
