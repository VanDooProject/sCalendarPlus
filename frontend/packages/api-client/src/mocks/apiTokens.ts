import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import { mockProblem } from './auth'

type ApiToken = components['schemas']['ApiTokenResponse']

const seed = (): ApiToken[] => [
  {
    id: '0192f2c4-0000-7000-8000-000000000701',
    name: 'Backup script',
    prefix: 'scal_pat_x7Kq',
    scopes: ['calendars:read', 'events:read'],
    createdAt: '2026-10-01T08:00:00Z',
    expiresAt: null,
    lastUsedAt: '2026-11-02T06:00:00Z',
    disabled: false,
  },
]

/** The mock user's API tokens (reset per test with {@link resetMockApiTokens}). */
export const mockApiTokens = {
  items: seed(),
  /** Free plan: read scopes only, one token. */
  freePlan: false,
}

export function resetMockApiTokens(): void {
  Object.assign(mockApiTokens, { items: seed(), freePlan: false })
}

/** Stateful handlers for `/api-tokens`. */
export function apiTokenHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  const instance = '/api/v1/api-tokens'
  return [
    http.get('/api/v1/api-tokens', ({ response }) =>
      response(200).json({ items: mockApiTokens.items }),
    ),
    http.post('/api/v1/api-tokens', async ({ request, response }) => {
      const body = await request.json()
      const scopes = body.scopes ?? []
      const refusal = !mockApiTokens.freePlan
        ? null
        : scopes.some((s) => !s.endsWith(':read'))
          ? 'feature_not_in_plan'
          : mockApiTokens.items.length > 0
            ? 'plan_limit_reached'
            : null
      if (refusal) {
        return response('default').json(mockProblem(refusal, 402, instance), { status: 402 })
      }
      const secret = `scal_pat_${crypto.randomUUID().replaceAll('-', '')}`
      const now = Date.now()
      const token: ApiToken = {
        id: crypto.randomUUID(),
        name: body.name ?? '',
        prefix: secret.slice(0, 13),
        scopes,
        createdAt: new Date(now).toISOString(),
        expiresAt: body.expiresInDays
          ? new Date(now + body.expiresInDays * 86_400_000).toISOString()
          : null,
        lastUsedAt: null,
        disabled: false,
      }
      mockApiTokens.items.push(token)
      return response(201).json({ apiToken: token, token: secret })
    }),
    http.delete('/api/v1/api-tokens/{id}', ({ params, response }) => {
      if (!mockApiTokens.items.some((t) => t.id === params.id)) {
        return response('default').json(mockProblem('not_found', 404, instance), { status: 404 })
      }
      mockApiTokens.items = mockApiTokens.items.filter((t) => t.id !== params.id)
      return response(204).empty()
    }),
  ]
}
