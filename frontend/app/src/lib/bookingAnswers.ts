import type { BookingFieldEntry } from '@scalenderplus/api-client'

/**
 * The guest's side of a booking form: values of the controls, checks before sending and the errors of
 * the api. The api validates everything again and more strictly (phone numbers, postal codes, VAT ids).
 */
export interface AddressValue {
  name: string
  company: string
  vatId: string
  street: string
  line2: string
  postalCode: string
  city: string
  region: string
  country: string
}

/** A file of the guest; without a token it is still being uploaded. */
export interface UploadedFile {
  token: string
  name: string
  size: number
}

export type AnswerValue = string | boolean | AddressValue | UploadedFile[]
export type AnswerValues = Record<string, AnswerValue>

/** Message key below `booking.errors` with its parameters. */
export interface AnswerError {
  key:
    | 'required'
    | 'email'
    | 'phone'
    | 'phoneCountry'
    | 'url'
    | 'date'
    | 'number'
    | 'min'
    | 'max'
    | 'minLength'
    | 'maxLength'
    | 'postalCode'
    | 'vatId'
    | 'nameOrCompany'
    | 'consent'
    | 'pattern'
    | 'uploading'
    | 'uploadAgain'
    | 'invalid'
  params?: Record<string, string | number>
  /** The host's own message, shown instead. */
  text?: string
}

/** By path as in the api's problem: `name`, `answers.{key}`, `answers.{key}.{part}`. */
export type AnswerErrors = Record<string, AnswerError>

export const isAddress = (type: string) => type === 'address' || type === 'billing_address'

export function emptyAddress(country: string | null): AddressValue {
  return {
    name: '',
    company: '',
    vatId: '',
    street: '',
    line2: '',
    postalCode: '',
    city: '',
    region: '',
    country: country ?? '',
  }
}

export function emptyAnswers(
  fields: readonly BookingFieldEntry[],
  country: string | null,
): AnswerValues {
  return Object.fromEntries(
    fields.map((f) => [
      f.key,
      isAddress(f.type)
        ? emptyAddress(country)
        : f.type === 'checkbox'
          ? false
          : f.type === 'file'
            ? []
            : '',
    ]),
  )
}

/**
 * The fields to ask, given the answers so far: without hidden ones and without those whose condition
 * does not hold. A select that is not asked itself has no answer. Same rule as the api's.
 */
export function askedFields(
  fields: readonly BookingFieldEntry[],
  values: AnswerValues,
): BookingFieldEntry[] {
  const chosen = new Map<string, string>()
  return fields.filter((field) => {
    const { showIf } = field
    if (field.hidden || (showIf && !showIf.options.includes(chosen.get(showIf.field) ?? '')))
      return false
    if (field.type === 'select') chosen.set(field.key, String(values[field.key] ?? ''))
    return true
  })
}

/** Whether anything but the (preselected) country was filled in. */
export const addressTouched = (a: AddressValue) =>
  Object.entries(a).some(([key, value]) => key !== 'country' && value.trim() !== '')

/** A host's expression for whole answers; null when the browser cannot use it. */
export function toPattern(pattern: string): RegExp | null {
  try {
    void new RegExp(pattern, 'u')
    return new RegExp(`^(?:${pattern})$`, 'u')
  } catch {
    return null
  }
}

const patternError = (field: BookingFieldEntry): AnswerError => ({
  key: 'pattern',
  ...(field.patternMessage ? { text: field.patternMessage } : {}),
})

function textError(
  field: BookingFieldEntry,
  value: string,
  country: string | null,
): AnswerError | null {
  switch (field.type) {
    case 'email':
      return /^[^\s@]+@[^\s@]+\.[^\s@]{2,}$/.test(value) ? null : { key: 'email' }
    case 'phone':
      if (!/^\+?[\d\s()/.-]{4,30}$/.test(value)) return { key: 'phone' }
      return country || /^(\+|00)/.test(value) ? null : { key: 'phoneCountry' }
    case 'url':
      return /^https?:\/\/[^\s/.]+\.\S+$/i.test(value) ? null : { key: 'url' }
    case 'date':
      return /^\d{4}-\d{2}-\d{2}$/.test(value) ? null : { key: 'date' }
    case 'number': {
      if (!/^-?\d+(\.\d+)?$/.test(value)) return { key: 'number' }
      const number = Number(value)
      if (field.min != null && number < field.min) return { key: 'min', params: { min: field.min } }
      if (field.max != null && number > field.max) return { key: 'max', params: { max: field.max } }
      return null
    }
    case 'text':
    case 'textarea':
      if (field.minLength != null && value.length < field.minLength)
        return { key: 'minLength', params: { min: field.minLength } }
      if (field.maxLength != null && value.length > field.maxLength)
        return { key: 'maxLength', params: { max: field.maxLength } }
      // One the browser does not understand is left to the api.
      return field.pattern && toPattern(field.pattern)?.test(value) === false
        ? patternError(field)
        : null
    default:
      return null
  }
}

/** Decimal comma and surrounding space are the guest's convenience, not part of the answer. */
const normalize = (field: BookingFieldEntry, value: string) =>
  field.type === 'number' ? value.trim().replace(',', '.') : value.trim()

export function validateAnswers(
  name: string,
  fields: readonly BookingFieldEntry[],
  values: AnswerValues,
  country: string | null,
): AnswerErrors {
  const errors: AnswerErrors = {}
  if (name.trim() === '') errors.name = { key: 'required' }
  for (const field of askedFields(fields, values)) {
    const path = `answers.${field.key}`
    const value = values[field.key]
    if (Array.isArray(value)) {
      if (value.some((f) => !f.token)) errors[path] = { key: 'uploading' }
      else if (field.required && value.length === 0) errors[path] = { key: 'required' }
    } else if (typeof value === 'object') {
      if (!field.required && !addressTouched(value)) continue
      for (const part of ['street', 'city', 'country'] as const) {
        if (value[part].trim() === '') errors[`${path}.${part}`] = { key: 'required' }
      }
      if (field.type === 'billing_address' && !value.name.trim() && !value.company.trim())
        errors[`${path}.name`] = { key: 'nameOrCompany' }
    } else if (typeof value === 'boolean') {
      if (field.required && !value) errors[path] = { key: 'consent' }
    } else {
      const text = normalize(field, value ?? '')
      if (text === '') {
        if (field.required) errors[path] = { key: 'required' }
        continue
      }
      const error = textError(field, text, country)
      if (error) errors[path] = error
    }
  }
  return errors
}

/** Body `answers`: empty ones and those of another flow are left out. */
export function answersBody(
  fields: readonly BookingFieldEntry[],
  values: AnswerValues,
): Record<string, unknown> {
  const body: Record<string, unknown> = {}
  for (const field of askedFields(fields, values)) {
    const value = values[field.key]
    if (Array.isArray(value)) {
      if (value.length > 0) body[field.key] = value.map((f) => f.token)
    } else if (typeof value === 'object') {
      if (!addressTouched(value)) continue
      const parts = Object.entries(value).filter(
        ([part, text]) =>
          text.trim() !== '' &&
          (field.type === 'billing_address' || !['name', 'company', 'vatId'].includes(part)),
      )
      body[field.key] = Object.fromEntries(parts.map(([part, text]) => [part, text.trim()]))
    } else if (typeof value === 'boolean') {
      body[field.key] = value
    } else if (value !== undefined && normalize(field, value) !== '') {
      body[field.key] = normalize(field, value)
    }
  }
  return body
}

/** The api's field errors as our messages (its texts are English): what the field asks for. */
export function apiAnswerErrors(
  errors: Record<string, string[]>,
  fields: readonly BookingFieldEntry[],
): AnswerErrors {
  const result: AnswerErrors = {}
  for (const path of Object.keys(errors)) {
    if (path === 'name') {
      result.name = { key: 'invalid' }
      continue
    }
    const [root, key, part] = path.split('.')
    const field = fields.find((f) => f.key === key)
    if (root !== 'answers' || !field) continue
    if (part === 'postalCode' || part === 'vatId') result[path] = { key: part }
    else if (part === 'name') result[path] = { key: 'nameOrCompany' }
    else if (['email', 'phone', 'url', 'date', 'number'].includes(field.type))
      result[path] = { key: field.type as 'email' }
    else if (field.type === 'checkbox') result[path] = { key: 'consent' }
    else if (field.type === 'file') result[path] = { key: 'uploadAgain' }
    else if (field.type === 'vat_id') result[path] = { key: 'vatId' }
    // Lengths were checked before sending.
    else if (field.type === 'text' && field.pattern) result[path] = patternError(field)
    else result[path] = { key: 'invalid' }
  }
  return result
}
