import { computed, onBeforeUnmount, ref } from 'vue'

/**
 * Reordering a list by a handle, with mouse, touch and pen. The dragged row follows the pointer and a
 * line shows where it lands; the list changes only when it is dropped, Escape cancels. Rows may differ
 * in height. Keyboard and menu moves are up to the component.
 */
export function useReorder(options: {
  rows: () => HTMLElement[]
  move: (from: number, to: number) => void
}) {
  const drag = ref<{ from: number; to: number; offset: number } | null>(null)
  let start = { pointer: 0, id: 0, y: 0, scroll: 0 }
  let frame = 0

  const update = () => {
    if (!drag.value) return
    const { from } = drag.value
    // The row lands behind every other row whose middle is above the pointer.
    const to = options.rows().filter((row, i) => {
      const { top, height } = row.getBoundingClientRect()
      return i !== from && top + height / 2 < start.pointer
    }).length
    drag.value = { from, to, offset: start.pointer - start.y + window.scrollY - start.scroll }
  }

  /** Scrolls while the pointer is near the upper (below the header) or lower edge. */
  const scroll = () => {
    const edge = 72
    const above = start.pointer - 64 - edge
    const below = start.pointer - (window.innerHeight - edge)
    const speed = above < 0 ? Math.max(above, -edge) : below > 0 ? Math.min(below, edge) : 0
    if (speed !== 0) {
      window.scrollBy(0, speed / 5)
      update()
    }
    frame = requestAnimationFrame(scroll)
  }

  const onMove = (event: PointerEvent) => {
    if (event.pointerId !== start.id) return
    start.pointer = event.clientY
    update()
  }
  const stop = () => {
    cancelAnimationFrame(frame)
    window.removeEventListener('pointermove', onMove)
    window.removeEventListener('pointerup', onUp)
    window.removeEventListener('pointercancel', cancel)
    window.removeEventListener('keydown', onKey, true)
    drag.value = null
  }
  const cancel = (event?: PointerEvent) => {
    if (!event || event.pointerId === start.id) stop()
  }
  const onUp = (event: PointerEvent) => {
    if (event.pointerId !== start.id || !drag.value) return
    const { from, to } = drag.value
    stop()
    if (from !== to) options.move(from, to)
  }
  const onKey = (event: KeyboardEvent) => {
    if (event.key !== 'Escape') return
    event.preventDefault()
    event.stopPropagation()
    stop()
  }

  /** `pointerdown` of the handle, which needs `touch-action: none`. */
  function begin(event: PointerEvent, from: number) {
    if (event.button !== 0 || drag.value) return
    start = {
      pointer: event.clientY,
      id: event.pointerId,
      y: event.clientY,
      scroll: window.scrollY,
    }
    drag.value = { from, to: from, offset: 0 }
    window.addEventListener('pointermove', onMove)
    window.addEventListener('pointerup', onUp)
    window.addEventListener('pointercancel', cancel)
    window.addEventListener('keydown', onKey, true)
    frame = requestAnimationFrame(scroll)
  }
  onBeforeUnmount(stop)

  /** Row index before which the line is drawn (`rows.length` = at the end), or null. */
  const line = computed(() => {
    if (!drag.value || drag.value.from === drag.value.to) return null
    const { from, to } = drag.value
    return to > from ? to + 1 : to
  })
  return { drag, line, begin }
}
