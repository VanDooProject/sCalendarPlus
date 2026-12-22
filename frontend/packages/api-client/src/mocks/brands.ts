import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import { mockProblem } from './auth'
import { mockOrganization } from './organizations'

type Brand = components['schemas']['BrandResponse']
type Settings = components['schemas']['SaveBrandRequest']
type PublicBrand = components['schemas']['PublicBrandResponse']

const createdAt = '2026-10-01T08:00:00Z'
/** A drawn "M", so that pages have a logo without a server. */
const logo =
  'data:image/svg+xml,' +
  encodeURIComponent(
    '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32"><circle cx="16" cy="16" r="16" fill="#0f766e"/><path d="M9 22V10l7 8 7-8v12" fill="none" stroke="#fff" stroke-width="3"/></svg>',
  )

/** A brand of the mock user. */
export const mockBrand: Brand = {
  id: '0192f2c4-0000-7000-8000-000000000a01',
  organizationId: null,
  name: 'Studio Mia',
  color: '#0f766e',
  theme: 'system',
  transparentBackground: false,
  imprintUrl: 'https://studio-mia.example/imprint',
  replyTo: 'hello@studio-mia.example',
  logoUrl: logo,
  createdAt,
  updatedAt: createdAt,
}

/** A brand of {@link mockOrganization}. */
export const mockOrganizationBrand: Brand = {
  ...mockBrand,
  id: '0192f2c4-0000-7000-8000-000000000a02',
  organizationId: mockOrganization.id,
  name: 'Lions Association',
  color: '#b45309',
  logoUrl: null,
}

export interface MockBrandsState {
  brands: Brand[]
  /** Whether the mock user has the add-on: guests see the brands. */
  active: boolean
  /** The mock user is on plan Free: guest pages name the product. */
  poweredBy: boolean
  /** Booking pages per brand id. */
  pages: Record<string, number>
}

const initialState = (): MockBrandsState => ({
  brands: [{ ...mockBrand }, { ...mockOrganizationBrand }],
  active: true,
  poweredBy: false,
  pages: { [mockBrand.id]: 1 },
})

/** Mutable brands of the mocks (reset with {@link resetMockBrands}). */
export const mockBrands: MockBrandsState = initialState()

export function resetMockBrands(): void {
  Object.assign(mockBrands, initialState())
}

/** What guests get with a booking page. */
export function publicLook(brandId: string | null): {
  brand: PublicBrand | null
  poweredBy: boolean
} {
  const brand = mockBrands.active && mockBrands.brands.find((b) => b.id === brandId)
  if (!brand) return { brand: null, poweredBy: mockBrands.poweredBy }
  const { name, logoUrl, color, theme, transparentBackground, imprintUrl } = brand
  return {
    brand: { name, logoUrl, color, theme, transparentBackground, imprintUrl },
    poweredBy: mockBrands.poweredBy,
  }
}

const fromSettings = (s: Settings) => ({
  name: s.name.trim(),
  color: s.color?.toLowerCase() ?? null,
  theme: s.theme ?? 'system',
  transparentBackground: s.transparentBackground ?? false,
  imprintUrl: s.imprintUrl ?? null,
  replyTo: s.replyTo ?? null,
  updatedAt: new Date().toISOString(),
})

/** Stateful handlers for `/brands*` (docs/architecture/booking.md "Brands"). */
export function brandHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  const find = (id: string) => mockBrands.brands.find((b) => b.id === id)
  const missing = (id: string) =>
    [mockProblem('not_found', 404, `/api/v1/brands/${id}`), { status: 404 }] as const
  const etag = (brand: Brand) => ({ headers: { ETag: `"${brand.updatedAt}"` } })
  const list = (organizationId: string | null) => ({
    items: mockBrands.brands.filter((b) => b.organizationId === organizationId),
    active: mockBrands.active,
    maxBrands: organizationId === null ? 1 : 5,
    maxPagesPerBrand: 3,
    pagesByBrand: mockBrands.pages,
  })
  return [
    http.get('/api/v1/brands', ({ query, response }) =>
      response(200).json(list(query.get('organizationId'))),
    ),
    http.get('/api/v1/calendars/{id}/brands', ({ response }) => response(200).json(list(null))),
    http.post('/api/v1/brands', async ({ request, response }) => {
      const { organizationId = null, ...settings } = await request.json()
      const { items, maxBrands } = list(organizationId)
      if (items.length >= maxBrands) {
        return response('default').json(mockProblem('conflict', 409, '/api/v1/brands'), {
          status: 409,
        })
      }
      const brand: Brand = {
        id: crypto.randomUUID(),
        organizationId,
        logoUrl: null,
        createdAt,
        ...fromSettings(settings),
      }
      mockBrands.brands.push(brand)
      return response(201).json(brand, etag(brand))
    }),
    http.get('/api/v1/brands/{id}', ({ params, response }) => {
      const brand = find(params.id)
      if (!brand) return response('default').json(...missing(params.id))
      return response(200).json(brand, etag(brand))
    }),
    http.put('/api/v1/brands/{id}', async ({ params, request, response }) => {
      const brand = find(params.id)
      if (!brand) return response('default').json(...missing(params.id))
      Object.assign(brand, fromSettings(await request.json()))
      return response(200).json(brand, etag(brand))
    }),
    http.delete('/api/v1/brands/{id}', ({ params, response }) => {
      if (!find(params.id)) return response('default').json(...missing(params.id))
      mockBrands.brands = mockBrands.brands.filter((b) => b.id !== params.id)
      return response(204).empty()
    }),
    http.put('/api/v1/brands/{id}/logo', ({ params, response }) => {
      const brand = find(params.id)
      if (!brand) return response('default').json(...missing(params.id))
      brand.logoUrl = logo
      return response(200).json(brand, etag(brand))
    }),
    http.delete('/api/v1/brands/{id}/logo', ({ params, response }) => {
      const brand = find(params.id)
      if (!brand) return response('default').json(...missing(params.id))
      brand.logoUrl = null
      return response(200).json(brand, etag(brand))
    }),
  ]
}
