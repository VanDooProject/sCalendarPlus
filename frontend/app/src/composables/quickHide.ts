import { onBeforeUnmount, onMounted, ref } from 'vue'
import { useQueryClient } from '@tanstack/vue-query'
import { useRouter } from 'vue-router'
import { edition } from '@edition'
import { sessionQueryKey, useLogout } from '@/composables/session'
import { closePaywall } from '@/composables/paywall'

/**
 * Quick-hide (docs/product/editions.md §6.1): a button or three quick presses of Shift replace the
 * app with a neutral screen at once and end the session. The state is kept in the browser until the
 * sign-out went through, so neither a reload nor a lost connection brings the calendar back; other
 * tabs follow.
 */
const storageKey = 'scal.hidden'
const presses = 3
const pressWindowMs = 1000

function readFlag(): boolean {
  try {
    return localStorage.getItem(storageKey) === '1'
  } catch {
    return false
  }
}

function writeFlag(on: boolean) {
  try {
    if (on) localStorage.setItem(storageKey, '1')
    else localStorage.removeItem(storageKey)
  } catch {
    // Storage blocked: hidden in this tab until it is reloaded.
  }
}

const hidden = ref(false)

/** `listen` (once, in App.vue): shortcut, other tabs, and the state left by an earlier page load. */
export function useQuickHide({ listen = false } = {}) {
  const queryClient = useQueryClient()
  const router = useRouter()
  const logout = useLogout()
  const available = edition.features.quickHide === true

  function cover() {
    hidden.value = true
    closePaywall()
    // Nothing of the account stays in memory behind the neutral screen.
    queryClient.clear()
    queryClient.setQueryData(sessionQueryKey, null)
  }

  function hide() {
    writeFlag(true)
    cover()
    // A failure (offline) is repeated by `resume`, which does not open the app before it succeeded.
    logout.mutate()
  }

  async function uncover() {
    await router.replace({ name: 'login' })
    hidden.value = false
  }

  /** Leaves the neutral screen for the login page; throws while the sign-out does not go through. */
  async function resume() {
    await logout.mutateAsync()
    writeFlag(false)
    await uncover()
  }

  if (listen) {
    hidden.value = available && readFlag()
    let times: number[] = []

    const onKeydown = (event: KeyboardEvent) => {
      if (event.key !== 'Shift') {
        times = []
        return
      }
      if (event.repeat || hidden.value || !queryClient.getQueryData(sessionQueryKey)) return
      times = [...times.filter((at) => event.timeStamp - at < pressWindowMs), event.timeStamp]
      if (times.length >= presses) {
        times = []
        hide()
      }
    }
    const onStorage = (event: StorageEvent) => {
      if (event.key !== storageKey) return
      if (event.newValue === '1') cover()
      else if (hidden.value) {
        // Another tab went on to the login: ask the api again who is signed in.
        queryClient.clear()
        void uncover()
      }
    }

    onMounted(() => {
      if (!available) return
      window.addEventListener('keydown', onKeydown, true)
      window.addEventListener('storage', onStorage)
    })
    onBeforeUnmount(() => {
      window.removeEventListener('keydown', onKeydown, true)
      window.removeEventListener('storage', onStorage)
    })
  }

  return { available, hidden, hide, resume }
}
