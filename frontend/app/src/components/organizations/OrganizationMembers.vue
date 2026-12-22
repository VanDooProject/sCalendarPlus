<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { UiButton, UiField, UiSelect, UiSpinner, useToast } from '@scalenderplus/ui'
import { api } from '@/api'
import ConfirmDialog from '@/components/ConfirmDialog.vue'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import UserAvatar from '@/components/UserAvatar.vue'
import OrganizationRoleBadge from '@/components/organizations/OrganizationRoleBadge.vue'
import { usePrincipalCandidates } from '@/composables/eventPermissions'
import {
  useOrganizationChange,
  useOrganizationMembers,
  type Organization,
  type OrganizationMember,
} from '@/composables/organizations'
import { useSession } from '@/composables/session'
import { call } from '@/lib/apiError'
import {
  asOrganizationRole,
  canManageOrganization,
  canRemoveMember,
  organizationErrorMessage,
  organizationRoles,
  rolesToGive,
  type OrganizationRole,
} from '@/lib/organizations'

/** Who belongs to an organization, with roles; being a member gives no access to calendars. */
const props = defineProps<{ organization: Organization }>()

const { t } = useI18n()
const toast = useToast()
const router = useRouter()
const { user } = useSession()
const run = useOrganizationChange()
const members = useOrganizationMembers(() => props.organization.id)

const myRole = computed(() => asOrganizationRole(props.organization.myRole))
const manages = computed(() => canManageOrganization(myRole.value))
const options = (roles: readonly OrganizationRole[]) =>
  roles.map((value) => ({ value, label: t(`organizations.roles.${value}`) }))

const rows = computed(() =>
  (members.data.value ?? []).map((member) => {
    const role = asOrganizationRole(member.role)
    const self = member.userId === user.value?.id
    return {
      member,
      role,
      self,
      roles: options(rolesToGive(myRole.value, role, self)),
      removable: canRemoveMember(myRole.value, role, self),
    }
  }),
)

const pending = ref(false)
const error = ref<string | null>(null)

async function setRole(userId: string, name: string, role: OrganizationRole): Promise<boolean> {
  pending.value = true
  error.value = null
  try {
    await run(() =>
      call(
        api.PUT('/api/v1/orgs/{id}/members/{userId}', {
          params: { path: { id: props.organization.id, userId } },
          body: { role },
        }),
      ),
    )
    toast.success(
      t('organizations.members.saved', { name, role: t(`organizations.roles.${role}`) }),
    )
    return true
  } catch (e) {
    error.value = organizationErrorMessage(t, e)
    return false
  } finally {
    pending.value = false
  }
}

// Adding: people from my groups who aren't in yet.
const { people } = usePrincipalCandidates(manages)
const candidates = computed(() => {
  const present = new Set((members.data.value ?? []).map((member) => member.userId))
  return people.value
    .filter((person) => !present.has(person.id))
    .map((person) => ({ value: person.id, label: person.name }))
})
const newMember = ref<string>()
const newRole = ref<OrganizationRole>('member')
const newRoles = computed(() => options(myRole.value === 'owner' ? organizationRoles : ['member']))

async function add() {
  const person = candidates.value.find((candidate) => candidate.value === newMember.value)
  if (!person) return
  if (await setRole(person.value, person.label, newRole.value)) {
    newMember.value = undefined
    newRole.value = 'member'
  }
}

const removing = ref<OrganizationMember | null>(null)
const removeOpen = ref(false)
const leaving = computed(() => removing.value?.userId === user.value?.id)
function askRemove(member: OrganizationMember) {
  removing.value = member
  removeOpen.value = true
}
async function remove() {
  const member = removing.value!
  const self = leaving.value
  const name = props.organization.name
  const request = () =>
    call(
      api.DELETE('/api/v1/orgs/{id}/members/{userId}', {
        params: { path: { id: props.organization.id, userId: member.userId } },
      }),
    )
  if (self) {
    await request()
    await router.push({ name: 'settings-organizations' })
    // The page of the organization is gone: only the list is left to reload.
    await run(() => Promise.resolve())
    toast.success(t('organizations.members.left', { name }))
  } else {
    await run(request)
    toast.success(t('organizations.members.removed', { name: member.displayName }))
  }
}
</script>

<template>
  <SettingsCard
    :title="t('organizations.members.title')"
    :description="t('organizations.members.description')"
  >
    <div class="flex flex-col gap-5 text-sm">
      <UiSpinner v-if="members.isPending.value" :label="t('common.loading')" />
      <div v-else-if="members.isError.value" class="flex flex-col items-start gap-3" role="alert">
        <p>{{ organizationErrorMessage(t, members.error.value) }}</p>
        <UiButton variant="secondary" size="sm" @click="members.refetch()">
          {{ t('common.retry') }}
        </UiButton>
      </div>
      <ul v-else class="divide-y divide-border" data-testid="organization-members">
        <li
          v-for="row in rows"
          :key="row.member.userId"
          class="flex flex-wrap items-center gap-3 py-3 first:pt-0"
          :data-testid="`organization-member-${row.member.userId}`"
        >
          <UserAvatar :name="row.member.displayName" />
          <span class="flex min-w-40 flex-1 flex-col gap-0.5">
            <span class="flex items-center gap-2">
              <span class="truncate font-medium">{{ row.member.displayName }}</span>
              <span
                v-if="row.self"
                class="rounded-full bg-surface-hover px-2 py-0.5 text-xs font-medium text-on-surface-muted"
              >
                {{ t('groups.you') }}
              </span>
            </span>
            <span v-if="row.member.email" class="truncate text-on-surface-muted">{{
              row.member.email
            }}</span>
          </span>
          <div v-if="row.roles.length > 1" class="w-36">
            <UiSelect
              :model-value="row.role"
              :options="row.roles"
              :disabled="pending"
              :aria-label="t('organizations.members.roleOf', { name: row.member.displayName })"
              :testid="`organization-role-${row.member.userId}`"
              @update:model-value="
                (role) => role && setRole(row.member.userId, row.member.displayName, role)
              "
            />
          </div>
          <OrganizationRoleBadge v-else :role="row.role" />
          <UiButton
            v-if="row.removable"
            variant="secondary"
            size="sm"
            :aria-label="
              row.self
                ? undefined
                : t('organizations.members.removeNamed', { name: row.member.displayName })
            "
            :data-testid="`organization-remove-${row.member.userId}`"
            @click="askRemove(row.member)"
          >
            {{ row.self ? t('organizations.members.leave') : t('organizations.members.remove') }}
          </UiButton>
        </li>
      </ul>

      <FormAlert v-if="error" :message="error" />
      <form
        v-if="manages && candidates.length > 0"
        class="flex flex-col gap-3 border-t border-border pt-5"
        data-testid="organization-add-member"
        @submit.prevent="add"
      >
        <div class="grid gap-3 sm:grid-cols-[1fr_10rem]">
          <UiField
            :label="t('organizations.members.add')"
            :hint="t('organizations.members.addHint')"
          >
            <UiSelect
              v-model="newMember"
              :options="candidates"
              :placeholder="t('organizations.members.choose')"
              testid="organization-member-select"
            />
          </UiField>
          <UiField :label="t('organizations.members.role')">
            <UiSelect v-model="newRole" :options="newRoles" testid="organization-member-role" />
          </UiField>
        </div>
        <UiButton
          type="submit"
          class="self-start"
          :disabled="!newMember"
          :loading="pending"
          data-testid="organization-member-add"
        >
          {{ t('organizations.members.submit') }}
        </UiButton>
      </form>
    </div>
    <ConfirmDialog
      v-model:open="removeOpen"
      :title="
        leaving
          ? t('organizations.members.leaveTitle', { name: organization.name })
          : t('organizations.members.removeTitle', { name: removing?.displayName ?? '' })
      "
      :description="
        leaving ? t('organizations.members.leaveText') : t('organizations.members.removeText')
      "
      :submit-label="leaving ? t('organizations.members.leave') : t('organizations.members.remove')"
      :action="remove"
      :error-message="(e) => organizationErrorMessage(t, e)"
    />
  </SettingsCard>
</template>
