import { computed } from 'vue'
import { useSession } from '@/composables/session'
import { clockOptions } from '@/lib/timeFormat'

/**
 * The user's 12 or 24 hour clock as `Intl.DateTimeFormat` options. Every format that shows a time
 * spreads it: `new Intl.DateTimeFormat(locale.value, { timeStyle: 'short', ...clock.value })`.
 * Empty for `auto` and signed-out visitors, so the language decides.
 */
export function useClock() {
  const { user } = useSession()
  return computed(() => clockOptions(user.value?.timeFormat))
}
