<script setup lang="ts">
import { ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { useQueryClient } from '@tanstack/vue-query'
import { Building2, ChevronRight, Plus } from '@lucide/vue'
import { UiButton, UiDialog, UiField, UiInput, UiSpinner, useToast } from '@scalendarplus/ui'
import { api } from '@/api'
import EmptyState from '@/components/EmptyState.vue'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import OrganizationRoleBadge from '@/components/organizations/OrganizationRoleBadge.vue'
import { useForm, useValidators } from '@/composables/form'
import { refreshOrganizations, useOrganizations } from '@/composables/organizations'
import { call } from '@/lib/apiError'

/** My organizations, and creating one where the instance offers it. */
const { t } = useI18n()
const router = useRouter()
const toast = useToast()
const queryClient = useQueryClient()
const rules = useValidators()
const organizations = useOrganizations()

const creating = ref(false)
const formRef = ref<HTMLFormElement>()
const form = useForm({ name: '' }, { formRef, validate: (v) => ({ name: rules.required(v.name) }) })
watch(creating, (open) => {
  if (open) form.reset()
})

async function create() {
  await form.submit(async (v) => {
    const { data } = await call(api.POST('/api/v1/orgs', { body: { name: v.name.trim() } }))
    await refreshOrganizations(queryClient)
    creating.value = false
    toast.success(t('organizations.create.created', { name: data.name }))
    await router.push({ name: 'organization', params: { organizationId: data.id } })
  })
}
</script>

<template>
  <SettingsCard :title="t('organizations.title')" :description="t('organizations.description')">
    <div v-if="organizations.isPending.value" class="flex justify-center py-6">
      <UiSpinner :label="t('common.loading')" />
    </div>
    <div
      v-else-if="organizations.isError.value"
      class="flex flex-col items-start gap-3 text-sm"
      role="alert"
    >
      <p>{{ t('organizations.loadError') }}</p>
      <UiButton variant="secondary" size="sm" @click="organizations.refetch()">
        {{ t('common.retry') }}
      </UiButton>
    </div>
    <template v-else-if="organizations.data.value">
      <EmptyState
        v-if="organizations.data.value.items.length === 0"
        :title="t('organizations.emptyTitle')"
        :description="t('organizations.emptyText')"
      >
        <template #icon><Building2 aria-hidden="true" /></template>
      </EmptyState>
      <ul v-else class="flex flex-col gap-2" data-testid="organization-list">
        <li v-for="organization in organizations.data.value.items" :key="organization.id">
          <RouterLink
            :to="{ name: 'organization', params: { organizationId: organization.id } }"
            class="flex items-center gap-3 rounded-xl border border-border p-4 text-sm transition-colors hover:border-border-strong hover:bg-surface-hover/40 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-focus"
            :data-testid="`organization-${organization.id}`"
          >
            <span class="flex min-w-0 flex-1 flex-col gap-1">
              <span class="truncate font-semibold">{{ organization.name }}</span>
              <span class="text-on-surface-muted">{{
                t('organizations.memberCount', organization.memberCount)
              }}</span>
            </span>
            <OrganizationRoleBadge :role="organization.myRole" />
            <ChevronRight class="size-5 shrink-0 text-on-surface-muted" aria-hidden="true" />
          </RouterLink>
        </li>
      </ul>
    </template>
    <template v-if="organizations.data.value?.canCreate" #footer>
      <UiButton data-testid="create-organization" @click="creating = true">
        <Plus class="size-4" aria-hidden="true" />{{ t('organizations.create.open') }}
      </UiButton>
    </template>
  </SettingsCard>

  <UiDialog
    v-model:open="creating"
    :title="t('organizations.create.title')"
    :description="t('organizations.create.description')"
    :close-label="t('common.close')"
    testid="create-organization-dialog"
  >
    <form
      id="create-organization-form"
      ref="formRef"
      class="flex flex-col gap-5"
      novalidate
      data-testid="create-organization-form"
      @submit.prevent="create"
    >
      <FormAlert :message="form.formError.value" />
      <UiField :label="t('organizations.name')" :errors="form.errors('name')" required>
        <UiInput
          v-model="form.values.name"
          name="name"
          maxlength="100"
          autocomplete="organization"
          data-testid="organization-name"
        />
      </UiField>
    </form>
    <template #footer>
      <UiButton variant="ghost" @click="creating = false">{{ t('common.cancel') }}</UiButton>
      <UiButton
        type="submit"
        form="create-organization-form"
        :loading="form.pending.value"
        data-testid="create-organization-submit"
      >
        {{ t('organizations.create.submit') }}
      </UiButton>
    </template>
  </UiDialog>
</template>
