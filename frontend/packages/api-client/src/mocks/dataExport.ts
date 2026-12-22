import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'

type DataExport = components['schemas']['DataExportResponse']

const none: DataExport = {
  status: 'none',
  requestedAt: null,
  completedAt: null,
  expiresAt: null,
  size: null,
}

/** The mock user's export; `polls` counts down the `GET`s until a pending one is ready. */
export const mockDataExport: { state: DataExport; polls: number } = { state: none, polls: 1 }

export function resetMockDataExport(): void {
  Object.assign(mockDataExport, { state: none, polls: 1 })
}

/** Stateful handlers for `/me/export` (the download itself is the browser's and not mocked). */
export function dataExportHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  return [
    http.get('/api/v1/me/export', ({ response }) => {
      if (mockDataExport.state.status === 'pending' && mockDataExport.polls-- <= 0) {
        const now = Date.now()
        mockDataExport.state = {
          ...mockDataExport.state,
          status: 'ready',
          completedAt: new Date(now).toISOString(),
          expiresAt: new Date(now + 7 * 24 * 60 * 60 * 1000).toISOString(),
          size: 48_200,
        }
      }
      return response(200).json(mockDataExport.state)
    }),
    http.post('/api/v1/me/export', ({ response }) => {
      if (mockDataExport.state.status !== 'pending') {
        mockDataExport.state = {
          ...none,
          status: 'pending',
          requestedAt: new Date().toISOString(),
        }
        mockDataExport.polls = 0
      }
      return response(202).json(mockDataExport.state)
    }),
  ]
}
