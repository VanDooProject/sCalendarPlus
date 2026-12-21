<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { useQueryClient } from '@tanstack/vue-query'
import { Trash2 } from '@lucide/vue'
import { UiButton, UiDialog, useToast } from '@scalenderplus/ui'
import type { SaveBookingPageRequest } from '@scalenderplus/api-client'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import PageForm from '@/components/booking/PageForm.vue'
import { bookingKeys } from '@/composables/booking'
import { useCurrentBookingPage } from '@/composables/currentBookingPage'
import { call } from '@/lib/apiError'
import { fromResponse, type PageDraft } from '@/lib/bookingPage'
import { calendarErrorMessage } from '@/lib/calendarLevels'
import { isApiError } from '@/lib/errorMessages'

const { t } = useI18n()
const router = useRouter()
const toast = useToast()
const queryClient = useQueryClient()
const { page, etag } = useCurrentBookingPage()
const initial = computed(() => fromResponse(page.value))

/** The page alone: `exact`, because its appointments did not change. */
const reload = (id: string) =>
  Promise.all([
    queryClient.invalidateQueries({ queryKey: bookingKeys.page(id), exact: true }),
    queryClient.invalidateQueries({ queryKey: bookingKeys.pages, exact: true }),
  ])

async function save(_draft: PageDraft, body: SaveBookingPageRequest) {
  const { id } = page.value
  try {
    await call(
      api.PUT('/api/v1/booking-pages/{id}', {
        params: { path: { id }, header: { 'If-Match': etag.value } },
        body,
      }),
    )
  } catch (error) {
    if (isApiError(error, 'precondition_failed')) await reload(id)
    throw error
  }
  await reload(id)
  toast.success(t('bookingPages.saved'))
}

const deleting = ref(false)
const deletePending = ref(false)
const deleteError = ref<string | null>(null)
async function remove() {
  const { id } = page.value
  deletePending.value = true
  deleteError.value = null
  try {
    await call(
      api.DELETE('/api/v1/booking-pages/{id}', {
        params: { path: { id }, header: { 'If-Match': etag.value } },
      }),
    )
    deleting.value = false
    await router.push({ name: 'booking' })
    queryClient.removeQueries({ queryKey: bookingKeys.page(id) })
    await queryClient.invalidateQueries({ queryKey: bookingKeys.pages, exact: true })
    toast.success(t('bookingPages.danger.deleted'))
  } catch (error) {
    if (isApiError(error, 'precondition_failed')) await reload(id)
    deleteError.value = calendarErrorMessage(t, error)
  } finally {
    deletePending.value = false
  }
}
</script>

<template>
  <div class="flex flex-col gap-6">
    <PageForm :initial="initial" :is-new="false" :submit-label="t('common.save')" :save="save" />
    <SettingsCard
      :title="t('bookingPages.danger.title')"
      :description="t('bookingPages.danger.description')"
    >
      <UiButton variant="danger" data-testid="booking-page-delete" @click="deleting = true">
        <Trash2 class="size-4" aria-hidden="true" />{{ t('bookingPages.danger.delete') }}
      </UiButton>
    </SettingsCard>
    <UiDialog
      v-model:open="deleting"
      :title="t('bookingPages.danger.confirmTitle')"
      :description="t('bookingPages.danger.description')"
      :close-label="t('common.close')"
      testid="booking-page-delete-dialog"
    >
      <FormAlert :message="deleteError" />
      <template #footer>
        <UiButton variant="ghost" @click="deleting = false">{{ t('common.cancel') }}</UiButton>
        <UiButton
          variant="danger"
          :loading="deletePending"
          data-testid="booking-page-delete-confirm"
          @click="remove"
        >
          {{ t('bookingPages.danger.delete') }}
        </UiButton>
      </template>
    </UiDialog>
  </div>
</template>
