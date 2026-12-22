<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { postToHost } from '@/lib/embed'

/** Page inside an iframe of another website: no header, reports its height to the script. */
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
    <main id="main" class="border border-border bg-surface-raised p-4 sm:p-6">
      <!-- The calendar keeps its month and the open event while a visitor registers for one. -->
      <RouterView v-slot="{ Component }">
        <KeepAlive include="EmbedCalendarView"><component :is="Component" /></KeepAlive>
      </RouterView>
    </main>
  </div>
</template>
