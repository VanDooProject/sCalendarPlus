import { onScopeDispose, shallowRef, watch } from 'vue'
import type { components } from '@scalendarplus/api-client'
import { useBrand } from '@/config'
import { paletteOf } from '@/lib/brandColor'
import { isEmbedPath } from '@/lib/embed'
import { useTheme } from './theme'

export type GuestBrand = components['schemas']['PublicBrandResponse']

/** How the booking page (or appointment) presents itself; the layouts around it read it. */
export interface GuestLook {
  brand: GuestBrand | null
  poweredBy: boolean
  /** Of the booking page, for the report link. */
  slug: string
}

/**
 * `undefined` while the page loads: the layouts show no name then, so that a customer's page never
 * flashes ours. `null`: there is no page (not found, error).
 */
const look = shallowRef<GuestLook | null | undefined>(null)

export const useGuestLook = () => look

/** Presents the whole document in the customer's brand while the calling view is shown. */
export function applyGuestLook(source: () => GuestLook | null | undefined) {
  const product = useBrand()
  const { force } = useTheme()
  const root = document.documentElement
  const icon = document.querySelector<HTMLLinkElement>('link[rel="icon"]')
  const productIcon = icon && { href: icon.getAttribute('href') ?? '', type: icon.type }

  function apply(brand: GuestBrand | null) {
    const palette = brand?.color ? paletteOf(brand.color) : null
    root.style.setProperty('--scal-brand-hue', String(palette?.hue ?? product.hue))
    if (palette) root.style.setProperty('--scal-brand-chroma', String(palette.chroma))
    else root.style.removeProperty('--scal-brand-chroma')
    const transparent = isEmbedPath() && !!brand?.transparentBackground
    root.classList.toggle('embed-transparent', transparent)
    // On the website's background the visitor's own setting could give light text on a light page.
    const fallback = transparent ? 'light' : null
    force(brand?.theme === 'light' || brand?.theme === 'dark' ? brand.theme : fallback)
    if (icon && productIcon) {
      icon.type = brand?.logoUrl ? '' : productIcon.type
      icon.href = brand?.logoUrl ?? productIcon.href
    }
  }

  watch(
    source,
    (value) => {
      look.value = value
      apply(value?.brand ?? null)
    },
    { immediate: true },
  )
  onScopeDispose(() => {
    look.value = null
    apply(null)
  })
}
