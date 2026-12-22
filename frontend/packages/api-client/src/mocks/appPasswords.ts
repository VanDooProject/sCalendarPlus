import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import { mockProblem } from './auth'

type AppPassword = components['schemas']['AppPasswordResponse']

/** An app password of the mock user's phone. */
export const mockAppPassword: AppPassword = {
  id: '0192f2c4-0000-7000-8000-000000000901',
  name: 'iPhone',
  lastUsedAt: '2026-10-16T07:45:00Z',
  createdAt: '2026-10-01T08:00:00Z',
}

/** Mutable app passwords of the mocks (reset per test with {@link resetMockAppPasswords}). */
export const mockAppPasswords: { items: AppPassword[]; sequence: number } = {
  items: [{ ...mockAppPassword }],
  sequence: 0,
}

export function resetMockAppPasswords(): void {
  mockAppPasswords.items = [{ ...mockAppPassword }]
  mockAppPasswords.sequence = 0
}

/** App passwords (`/api/v1/app-passwords`) like the api: the secret only in the create response. */
export function appPasswordHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  return [
    http.get('/api/v1/app-passwords', ({ response }) =>
      response(200).json({
        items: mockAppPasswords.items,
        serverUrl: 'http://localhost:5173/dav/',
      }),
    ),

    http.post('/api/v1/app-passwords', async ({ request, response }) => {
      const { name } = await request.json()
      mockAppPasswords.sequence += 1
      const appPassword: AppPassword = {
        id: `0192f2c4-0000-7000-8000-${String(950 + mockAppPasswords.sequence).padStart(12, '0')}`,
        name: name.trim(),
        lastUsedAt: null,
        createdAt: new Date().toISOString(),
      }
      mockAppPasswords.items = [...mockAppPasswords.items, appPassword]
      return response(201).json({ appPassword, password: 'mock-secr-etxx-xxxx-xxxx-xxxx' })
    }),

    http.delete('/api/v1/app-passwords/{id}', ({ params, response }) => {
      if (!mockAppPasswords.items.some((p) => p.id === params.id)) {
        return new Response(
          JSON.stringify(mockProblem('not_found', 404, `/api/v1/app-passwords/${params.id}`)),
          { status: 404, headers: { 'Content-Type': 'application/problem+json' } },
        )
      }
      mockAppPasswords.items = mockAppPasswords.items.filter((p) => p.id !== params.id)
      return response(204).empty()
    }),
  ]
}
