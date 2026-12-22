import type { InjectionKey } from 'vue'
import type { BookingFileLimitsResponse } from '@scalenderplus/api-client'
import { api } from '@/api'
import { call } from './apiError'
import type { UploadedFile } from './bookingAnswers'

/** Used by the preview until the api tells the instance's limits. */
export const defaultFileLimits: BookingFileLimitsResponse = {
  maxCount: 3,
  maxBytes: 5 * 1024 * 1024,
  types: ['application/pdf', 'image/jpeg', 'image/png', 'image/webp'],
  days: 14,
}

/** What the fields for files need from the form around them; the preview uploads nothing. */
export interface FileUploads {
  limits: () => BookingFileLimitsResponse
  upload: (field: string, file: File) => Promise<UploadedFile>
}
export const fileUploads = Symbol('fileUploads') as InjectionKey<FileUploads>

export async function uploadBookingFile(
  slug: string,
  field: string,
  file: File,
): Promise<UploadedFile> {
  const { data } = await call(
    api.POST('/api/v1/public/booking-pages/{slug}/files', {
      params: { path: { slug } },
      // The contract types files as text.
      body: { field, file: file as unknown as string },
      bodySerializer: () => {
        const form = new FormData()
        form.append('field', field)
        form.append('file', file, file.name)
        return form
      },
    }),
  )
  return data
}

/** `1.4 MB`, `220 KB`. */
export function fileSize(bytes: number, locale: string): string {
  const mega = bytes >= 1024 * 1024
  return new Intl.NumberFormat(locale, {
    style: 'unit',
    unit: mega ? 'megabyte' : 'kilobyte',
    maximumFractionDigits: mega ? 1 : 0,
  }).format(mega ? bytes / 1024 / 1024 : Math.max(1, bytes / 1024))
}
