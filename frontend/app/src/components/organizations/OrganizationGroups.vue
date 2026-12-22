<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { Snowflake } from '@lucide/vue'
import { UiButton, UiField, UiSelect, UiSpinner, useToast } from '@scalenderplus/ui'
import { api } from '@/api'
import ConfirmDialog from '@/components/ConfirmDialog.vue'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import { useGroups } from '@/composables/groups'
import {
  useOrganizationChange,
  useOrganizationGroups,
  type Organization,
  type OrganizationGroup,
} from '@/composables/organizations'
import { useSession } from '@/composables/session'
import { call } from '@/lib/apiError'
import { organizationErrorMessage, takesGroups } from '@/lib/organizations'

/** The groups an organization pays for: bring in the ones I'm billing owner of, take any out. */
const props = defineProps<{ organization: Organization }>()

const { t } = useI18n()
const toast = useToast()
const { user } = useSession()
const run = useOrganizationChange()
const groups = useOrganizationGroups(() => props.organization.id)
const mine = useGroups()

const candidates = computed(() =>
  (mine.data.value ?? [])
    .filter((group) => group.billingOwnerId === user.value?.id && !group.organizationId)
    .map((group) => ({ value: group.id, label: group.name })),
)
const selected = ref<string>()
const pending = ref(false)
const error = ref<string | null>(null)

const pathOf = (groupId: string) => ({
  params: { path: { id: props.organization.id, groupId } },
})

async function add() {
  const group = candidates.value.find((candidate) => candidate.value === selected.value)
  if (!group) return
  pending.value = true
  error.value = null
  try {
    await run(() => call(api.PUT('/api/v1/orgs/{id}/groups/{groupId}', pathOf(group.value))))
    selected.value = undefined
    toast.success(t('organizations.groups.added', { group: group.label }))
  } catch (e) {
    error.value = organizationErrorMessage(t, e, 'addGroup')
  } finally {
    pending.value = false
  }
}

const removing = ref<OrganizationGroup | null>(null)
const removeOpen = ref(false)
function askRemove(group: OrganizationGroup) {
  removing.value = group
  removeOpen.value = true
}
async function remove() {
  const group = removing.value!
  await run(() => call(api.DELETE('/api/v1/orgs/{id}/groups/{groupId}', pathOf(group.id))))
  toast.success(t('organizations.groups.removed', { group: group.name }))
}
</script>

<template>
  <SettingsCard
    :title="t('organizations.groups.title')"
    :description="t('organizations.groups.description')"
  >
    <div class="flex flex-col gap-5 text-sm">
      <UiSpinner v-if="groups.isPending.value" :label="t('common.loading')" />
      <div v-else-if="groups.isError.value" class="flex flex-col items-start gap-3" role="alert">
        <p>{{ organizationErrorMessage(t, groups.error.value) }}</p>
        <UiButton variant="secondary" size="sm" @click="groups.refetch()">
          {{ t('common.retry') }}
        </UiButton>
      </div>
      <p
        v-else-if="groups.data.value?.length === 0"
        class="text-on-surface-muted"
        data-testid="organization-groups-empty"
      >
        {{ t('organizations.groups.empty') }}
      </p>
      <ul v-else class="divide-y divide-border" data-testid="organization-groups">
        <li
          v-for="group in groups.data.value"
          :key="group.id"
          class="flex items-center gap-3 py-3 first:pt-0"
          :data-testid="`organization-group-${group.id}`"
        >
          <span class="flex min-w-0 flex-1 flex-col gap-0.5">
            <span class="flex items-center gap-2">
              <span class="truncate font-medium">{{ group.name }}</span>
              <Snowflake
                v-if="group.frozen"
                class="size-4 shrink-0 text-on-surface-muted"
                role="img"
                :aria-label="t('groups.frozen')"
              />
            </span>
            <span class="text-on-surface-muted">{{
              t('groups.memberCount', group.memberCount)
            }}</span>
          </span>
          <UiButton
            variant="secondary"
            size="sm"
            :aria-label="t('organizations.groups.removeNamed', { group: group.name })"
            :data-testid="`organization-group-remove-${group.id}`"
            @click="askRemove(group)"
          >
            {{ t('organizations.groups.remove') }}
          </UiButton>
        </li>
      </ul>

      <p
        v-if="!takesGroups(organization.plan)"
        class="text-on-surface-muted"
        data-testid="organization-needs-team"
      >
        {{ t('organizations.groups.needsTeam') }}
      </p>
      <form
        v-else-if="candidates.length > 0"
        class="flex flex-col gap-3 border-t border-border pt-5"
        data-testid="organization-add-group"
        @submit.prevent="add"
      >
        <FormAlert v-if="error" :message="error" />
        <UiField :label="t('organizations.groups.add')" :hint="t('organizations.groups.addHint')">
          <UiSelect
            v-model="selected"
            :options="candidates"
            :placeholder="t('organizations.groups.choose')"
            testid="organization-group-select"
          />
        </UiField>
        <UiButton
          type="submit"
          class="self-start"
          :disabled="!selected"
          :loading="pending"
          data-testid="organization-group-add"
        >
          {{ t('organizations.groups.submit') }}
        </UiButton>
      </form>
      <p v-else-if="mine.isSuccess.value" class="text-on-surface-muted">
        {{ t('organizations.groups.noneToAdd') }}
      </p>
    </div>
    <ConfirmDialog
      v-model:open="removeOpen"
      :title="t('organizations.groups.removeTitle', { group: removing?.name ?? '' })"
      :description="t('organizations.groups.removeText')"
      :submit-label="t('organizations.groups.remove')"
      :action="remove"
      :error-message="(e) => organizationErrorMessage(t, e)"
    />
  </SettingsCard>
</template>
