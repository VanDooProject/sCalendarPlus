import { onScopeDispose, ref, watch } from 'vue'
import { useRoute, useRouter, type RouteLocationRaw } from 'vue-router'

export type CheckoutReturned = 'waiting' | 'done' | 'slow' | 'cancelled' | null

const pollInterval = 2000
const pollAttempts = 15

/**
 * The way back from the provider's checkout (`?checkout=success|cancelled`). The plan changes when
 * the provider reports the payment, so after a success `paid` is asked until it has.
 */
export function useCheckoutReturn(options: {
  /** Reloads the subscription and says whether it grants a plan now. */
  paid: () => Promise<boolean>
  onPaid: () => unknown
  /** The page without the query: a reload or a bookmark must not show the message again. */
  page: () => RouteLocationRaw
}) {
  const route = useRoute()
  const router = useRouter()
  const returned = ref<CheckoutReturned>(null)
  let timer: ReturnType<typeof setTimeout> | undefined

  async function poll(attempt: number) {
    const paid = await options.paid()
    if (returned.value !== 'waiting') return
    if (paid) {
      returned.value = 'done'
      await options.onPaid()
    } else if (attempt >= pollAttempts) {
      returned.value = 'slow'
    } else {
      timer = setTimeout(() => void poll(attempt + 1), pollInterval)
    }
  }

  watch(
    () => route.query.checkout,
    (result) => {
      if (result === undefined) return
      if (result === 'cancelled') returned.value = 'cancelled'
      if (result === 'success') {
        returned.value = 'waiting'
        void poll(1)
      }
      void router.replace(options.page())
    },
    { immediate: true },
  )
  onScopeDispose(() => {
    clearTimeout(timer)
    returned.value = null
  })
  return returned
}
