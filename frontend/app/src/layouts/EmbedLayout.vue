<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import GuestFooter from '@/components/booking/GuestFooter.vue'
import { useGuestLook } from '@/composables/guestLook'
import { postToHost } from '@/lib/embed'

/** Page inside an iframe of another website: no header, reports its height to the script. */
const look = useGuestLook()
const transparent = computed(() => look.value?.brand?.transparentBackground === true)
const root = ref<HTMLElement>()
let observer: ResizeObserver | undefined

onMounted(() => {
  const element = root.value
  if (!element) return
  observer = new ResizeObserver(() =>
    postToHost({ type: 'scal:height', height: element.offsetHeight }),
  )
  observer.observe(element)
})
onBeforeUnmount(() => observer?.disconnect())
</script>

<template>
  <div ref="root" data-testid="embed">
    <main id="main" :class="transparent ? '' : 'border border-border bg-surface-raised p-4 sm:p-6'">
      <!-- The calendar keeps its month and the open event while a visitor registers for one. -->
      <RouterView v-slot="{ Component }">
        <KeepAlive include="EmbedCalendarView"><component :is="Component" /></KeepAlive>
      </RouterView>
    </main>
    <GuestFooter class="py-2" />
  </div>
</template>
