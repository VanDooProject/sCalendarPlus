import { afterEach, describe, expect, it, vi } from 'vitest'
import { mockDataExport } from '@scalendarplus/api-client/mocks'
import { byTestId, click, mountApp, queryTestId, resetDom, until } from './app'
import { useMockApi } from './msw'

useMockApi()

afterEach(() => {
  vi.useRealTimers()
  resetDom()
})

describe('personal data export', () => {
  it('requests an export and offers the download when it is ready', async () => {
    await mountApp('/settings/profile')
    await until(() => !(byTestId('data-export-request') as HTMLButtonElement).disabled)
    expect(queryTestId('data-export-download')).toBeNull()

    await click('data-export-request')
    await until(() => queryTestId('data-export-pending') !== null)
    expect(queryTestId('data-export-request')).toBeNull()

    await vi.waitFor(() => expect(queryTestId('data-export-ready')).not.toBeNull(), 4500)
    const link = byTestId('data-export-download')
    expect(link.getAttribute('href')).toBe('/api/v1/me/export/download')
    expect(link.textContent).toContain('48 kB')
  }, 10_000)

  it('says when an export failed and allows another try', async () => {
    mockDataExport.state = { ...mockDataExport.state, status: 'failed' }
    await mountApp('/settings/profile')
    await until(() => queryTestId('data-export-failed') !== null)
    await click('data-export-request')
    await until(() => queryTestId('data-export-pending') !== null)
    expect(queryTestId('data-export-failed')).toBeNull()
  })
})
