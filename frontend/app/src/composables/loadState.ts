import { computed, type ComputedRef, type Ref } from 'vue'

/** The parts of a `useQuery` result that {@link useLoadState} reads. */
interface LoadingQuery {
  isPending: Readonly<Ref<boolean>>
  isError: Readonly<Ref<boolean>>
  failureCount: Readonly<Ref<number>>
  errorUpdateCount: Readonly<Ref<number>>
}

/**
 * Loading and error state of a list or page without flicker. A query without data is `isPending`
 * during its automatic retries and again after "Try again", so a view bound to `isPending` jumps
 * between skeleton and error. Here the first failed attempt shows the error, and it stays until
 * data arrives.
 */
export function useLoadState(query: LoadingQuery): {
  /** The first attempt is running: show the skeleton. */
  loading: ComputedRef<boolean>
  /** An attempt failed and there is no data yet, or a refetch failed for good: show the error. */
  failed: ComputedRef<boolean>
} {
  const failedBefore = computed(
    () => query.failureCount.value > 0 || query.errorUpdateCount.value > 0,
  )
  return {
    loading: computed(() => query.isPending.value && !failedBefore.value),
    failed: computed(() => query.isError.value || (query.isPending.value && failedBefore.value)),
  }
}
