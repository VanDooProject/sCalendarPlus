<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useMutation, useQueryClient } from '@tanstack/vue-query'
import { UiButton, UiCheckbox, UiDialog, useToast } from '@scalendarplus/ui'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import { calendarsQueryKey } from '@/composables/calendars'
import { groupKeys } from '@/composables/groups'
import { call } from '@/lib/apiError'
import { errorMessage } from '@/lib/errorMessages'

/** After a downgrade: which calendars or groups stay active; the others are read-only (frozen). */
const props = defineProps<{
  kind: 'calendars' | 'groups'
  items: readonly { id: string; name: string; frozen: boolean }[]
  max: number
}>()
const open = defineModel<boolean>('open', { default: false })

const { t } = useI18n()
const toast = useToast()
const queryClient = useQueryClient()

const chosen = ref<string[]>([])
const full = computed(() => chosen.value.length >= props.max)

const save = useMutation({
  meta: { handlesErrors: true },
  mutationFn: async () => {
    if (props.kind === 'calendars') {
      await call(api.PUT('/api/v1/me/active-calendars', { body: { calendarIds: chosen.value } }))
    } else {
      await call(api.PUT('/api/v1/me/active-groups', { body: { groupIds: chosen.value } }))
    }
  },
  onSuccess: async () => {
    await queryClient.invalidateQueries({
      queryKey: props.kind === 'calendars' ? calendarsQueryKey : groupKeys.all,
    })
    open.value = false
    toast.success(t('settings.billing.choose.saved'))
  },
})

watch(open, (isOpen) => {
  if (!isOpen) return
  save.reset()
  chosen.value = props.items.filter((item) => !item.frozen).map((item) => item.id)
})

function toggle(id: string, on: boolean) {
  chosen.value = on ? [...chosen.value, id] : chosen.value.filter((other) => other !== id)
}
</script>

<template>
  <UiDialog
    v-model:open="open"
    :title="t(`settings.billing.choose.${kind}`)"
    :description="t('settings.billing.choose.description')"
    :close-label="t('common.close')"
    testid="choose-active-dialog"
  >
    <div class="flex flex-col gap-4">
      <FormAlert :message="save.error.value ? errorMessage(t, save.error.value) : null" />
      <p class="text-sm font-medium" role="status" data-testid="choose-active-count">
        {{ t('settings.billing.choose.count', { count: chosen.length, max }) }}
      </p>
      <ul class="flex flex-col gap-3">
        <li v-for="item in items" :key="item.id">
          <UiCheckbox
            :id="`choose-${item.id}`"
            :label="item.name"
            :model-value="chosen.includes(item.id)"
            :disabled="full && !chosen.includes(item.id)"
            @update:model-value="toggle(item.id, $event)"
          />
        </li>
      </ul>
    </div>
    <template #footer>
      <UiButton variant="ghost" @click="open = false">{{ t('common.cancel') }}</UiButton>
      <UiButton
        :disabled="chosen.length > max"
        :loading="save.isPending.value"
        data-testid="choose-active-save"
        @click="save.mutate()"
      >
        {{ t('common.save') }}
      </UiButton>
    </template>
  </UiDialog>
</template>
