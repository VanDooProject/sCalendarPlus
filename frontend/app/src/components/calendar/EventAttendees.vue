<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import { Trash2, UserPlus } from '@lucide/vue'
import { UiButton, UiCheckbox, UiField, UiSelect } from '@scalenderplus/ui'
import type { AttendeeResponse, EventResponse } from '@scalenderplus/api-client'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import { offerUpgrade } from '@/composables/paywall'
import { usePrincipalCandidates } from '@/composables/eventPermissions'
import { useSession } from '@/composables/session'
import { call } from '@/lib/apiError'
import { isEditable } from '@/lib/calendarView'
import { errorMessage, isApiError } from '@/lib/errorMessages'
import { violationMessage, violationsOf } from '@/lib/eventPermissions'

/**
 * Who is invited and how they answered; my own answer; editors invite people from their groups.
 * Inviting someone who cannot read the event shares it with them (api.md "Attendees and RSVP").
 */
const props = defineProps<{ event: EventResponse }>()

const { t } = useI18n()
const { user } = useSession()
const queryClient = useQueryClient()

const key = computed(() => ['event-attendees', props.event.id])
const attendees = useQuery({
  queryKey: key,
  queryFn: async () =>
    (
      await call(
        api.GET('/api/v1/events/{id}/attendees', { params: { path: { id: props.event.id } } }),
      )
    ).data.items,
})
const items = computed<AttendeeResponse[]>(() => attendees.data.value ?? [])
const mine = computed(() => items.value.find((a) => a.userId === user.value?.id))
const editable = computed(() => isEditable(props.event))

const answers = ['accepted', 'tentative', 'declined'] as const
const inviting = ref(false)
const { people } = usePrincipalCandidates(inviting)
const candidates = computed(() =>
  people.value
    .filter((p) => !items.value.some((a) => a.userId === p.id))
    .map((p) => ({ value: p.id, label: p.name })),
)
const invitee = ref<string>()
const optional = ref(false)

const error = ref<string | null>(null)
const busy = ref(false)
watch(
  () => props.event.id,
  () => {
    error.value = null
    inviting.value = false
    invitee.value = undefined
    optional.value = false
  },
)

function messageOf(e: unknown): string {
  const [violation] = violationsOf(e)
  if (violation) return violationMessage(t, violation.reason)
  if (isApiError(e, 'insufficient_permission')) return t('attendees.errors.cannotShare')
  if (isApiError(e, 'plan_limit_reached')) return t('permissions.errors.planLimit')
  return errorMessage(t, e)
}

/** Runs a change; the result (or a reload after a removal) replaces the list. */
async function change(action: () => Promise<AttendeeResponse[] | undefined>) {
  const changed = key.value
  busy.value = true
  error.value = null
  try {
    const list = await action()
    if (list) queryClient.setQueryData(changed, list)
    else await queryClient.invalidateQueries({ queryKey: changed })
    return true
  } catch (e) {
    offerUpgrade(e)
    error.value = messageOf(e)
    return false
  } finally {
    busy.value = false
  }
}

const respond = (response: string) =>
  change(
    async () =>
      (
        await call(
          api.POST('/api/v1/events/{id}/rsvp', {
            params: { path: { id: props.event.id } },
            body: { response },
          }),
        )
      ).data.items,
  )

async function invite() {
  const userId = invitee.value
  if (!userId) return
  const done = await change(
    async () =>
      (
        await call(
          api.POST('/api/v1/events/{id}/attendees', {
            params: { path: { id: props.event.id } },
            body: { userIds: [userId], optional: optional.value },
          }),
        )
      ).data.items,
  )
  if (!done) return
  invitee.value = undefined
  optional.value = false
  await queryClient.invalidateQueries({ queryKey: ['events'] }) // it may have shared the event
}

async function remove(attendee: AttendeeResponse) {
  const done = await change(async () => {
    await call(
      api.DELETE('/api/v1/events/{id}/attendees/{userId}', {
        params: { path: { id: props.event.id, userId: attendee.userId } },
      }),
    )
    return undefined
  })
  if (done) await queryClient.invalidateQueries({ queryKey: ['events'] })
}
</script>

<template>
  <section
    v-if="items.length || editable || attendees.isError.value"
    class="mt-3 flex flex-col gap-3 border-t border-border pt-3 text-sm"
    :aria-label="t('attendees.title')"
    data-testid="event-attendees"
  >
    <h3 class="font-medium">{{ t('attendees.title') }}</h3>
    <FormAlert
      :message="error ?? (attendees.error.value ? errorMessage(t, attendees.error.value) : null)"
    />

    <div
      v-if="mine"
      role="group"
      :aria-label="t('attendees.yourAnswer')"
      class="flex flex-wrap items-center gap-2"
      data-testid="rsvp"
    >
      <span>{{ t('attendees.yourAnswer') }}</span>
      <UiButton
        v-for="answer in answers"
        :key="answer"
        size="sm"
        :variant="mine.status === answer ? 'primary' : 'secondary'"
        :aria-pressed="mine.status === answer"
        :disabled="busy"
        :data-testid="`rsvp-${answer}`"
        @click="respond(answer)"
      >
        {{ t(`attendees.answers.${answer}`) }}
      </UiButton>
    </div>

    <ul v-if="items.length" class="flex flex-col gap-1">
      <li
        v-for="attendee in items"
        :key="attendee.userId"
        class="flex min-h-8 items-center gap-2"
        :data-testid="`attendee-${attendee.userId}`"
      >
        <span class="min-w-0 flex-1 truncate">
          {{ attendee.displayName }}
          <span v-if="attendee.optional" class="text-on-surface-muted">
            {{ t('attendees.optionalMark') }}
          </span>
        </span>
        <span class="text-on-surface-muted">{{ t(`attendees.status.${attendee.status}`) }}</span>
        <UiButton
          v-if="editable || attendee.userId === user?.id"
          variant="ghost"
          size="icon"
          :disabled="busy"
          :aria-label="t('attendees.remove', { name: attendee.displayName })"
          :data-testid="`attendee-remove-${attendee.userId}`"
          @click="remove(attendee)"
        >
          <Trash2 class="size-4" aria-hidden="true" />
        </UiButton>
      </li>
    </ul>

    <template v-if="editable">
      <div v-if="!inviting">
        <UiButton
          size="sm"
          variant="secondary"
          data-testid="attendees-open"
          @click="inviting = true"
        >
          <UserPlus class="size-4" aria-hidden="true" />{{ t('attendees.invite') }}
        </UiButton>
      </div>
      <form v-else class="flex flex-col gap-3" @submit.prevent="invite">
        <UiField :label="t('attendees.person')" :hint="t('attendees.hint')">
          <UiSelect
            v-model="invitee"
            :options="candidates"
            :placeholder="t('attendees.personPlaceholder')"
            testid="attendee-person"
          />
        </UiField>
        <UiCheckbox v-model="optional" :label="t('attendees.optional')" />
        <div>
          <UiButton
            type="submit"
            size="sm"
            :disabled="!invitee"
            :loading="busy"
            data-testid="attendee-invite"
          >
            {{ t('attendees.invite') }}
          </UiButton>
        </div>
      </form>
    </template>
  </section>
</template>
