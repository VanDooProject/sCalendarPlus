<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { UiButton, UiDialog, UiSpinner } from '@scalendarplus/ui'
import PlanGrantSection from '@/components/admin/PlanGrantSection.vue'
import FormAlert from '@/components/FormAlert.vue'
import { useAdminOrganization, useDateTime } from '@/composables/admin'
import { errorMessage } from '@/lib/errorMessages'

/** An organization in the admin console: numbers, whom to contact, and a plan given by hand. */
const props = defineProps<{ organizationId: string }>()
const open = defineModel<boolean>('open', { required: true })

const { t, n } = useI18n()
const dateTime = useDateTime()
const details = useAdminOrganization(() => props.organizationId)
const organization = computed(() => details.data.value?.organization)
const facts = computed(() => {
  const d = details.data.value
  if (!d) return []
  return [
    [t('admin.users.plan'), d.plan],
    [t('admin.users.created'), dateTime(d.organization.createdAt)],
    [t('admin.organizations.members'), n(d.organization.memberCount)],
    [t('admin.organizations.groups'), n(d.organization.groupCount)],
  ]
})
</script>

<template>
  <UiDialog
    v-model:open="open"
    :title="organization?.name ?? t('admin.users.details')"
    :close-label="t('common.close')"
    testid="admin-organization-dialog"
  >
    <UiSpinner
      v-if="details.isPending.value"
      class="mx-auto size-6 text-primary"
      :label="t('common.loading')"
    />
    <FormAlert v-else-if="!organization" :message="errorMessage(t, details.error.value)" />
    <div v-else class="flex flex-col gap-5">
      <dl class="grid grid-cols-2 gap-x-4 gap-y-3 text-sm" data-testid="admin-organization-facts">
        <div v-for="[label, value] in facts" :key="label">
          <dt class="text-on-surface-muted">{{ label }}</dt>
          <dd class="font-medium break-words">{{ value }}</dd>
        </div>
        <div class="col-span-2">
          <dt class="text-on-surface-muted">{{ t('admin.organizations.owners') }}</dt>
          <dd
            v-for="owner in details.data.value?.owners"
            :key="owner.id"
            class="font-medium break-all"
          >
            {{ owner.displayName }} ({{ owner.email }})
          </dd>
        </div>
      </dl>
      <PlanGrantSection :subject="{ type: 'organization', id: organization.id }" />
      <PlanGrantSection :subject="{ type: 'organization', id: organization.id }" branding />
    </div>
    <template #footer>
      <UiButton variant="ghost" @click="open = false">{{ t('common.close') }}</UiButton>
    </template>
  </UiDialog>
</template>
