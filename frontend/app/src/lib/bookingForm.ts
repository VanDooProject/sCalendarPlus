import type { InjectionKey, Ref } from 'vue'
import type { BookingFieldEntry, BookingPageResponse } from '@scalendarplus/api-client'
import type { Locale } from '@/i18n'
import { toPattern } from './bookingAnswers'
import { number, pageLanguage, rangeError, type FormPart, type PageError } from './bookingPage'
import {
  emptyTexts,
  mainText,
  makeTexts,
  moveText,
  textIn,
  translationsOf,
  type Texts,
} from './bookingTexts'

/** The form builder's side of a booking form: fields and options with ids, texts in every language. */
export const fieldTypes = [
  'text',
  'textarea',
  'email',
  'phone',
  'address',
  'billing_address',
  'number',
  'date',
  'url',
  'select',
  'checkbox',
  'vat_id',
  'file',
] as const
export type FieldType = (typeof fieldTypes)[number]

/** Whether the page can take files; without it their type is not offered. */
export const canTakeFiles = Symbol('canTakeFiles') as InjectionKey<Ref<boolean>>

export interface OptionDraft {
  id: number
  /** Empty for new options: made from the label when saving. */
  key: string
  label: Texts
}

/** Refers to ids, so renaming, translating and moving fields or options changes no flow. */
export interface ConditionDraft {
  field: number
  options: number[]
}

export interface FieldDraft {
  /** Stable while editing (list key); not sent. */
  id: number
  /** Empty for new fields: made from the label when saving. */
  key: string
  type: FieldType
  label: Texts
  required: boolean
  hidden: boolean
  help: Texts
  minLength: string
  maxLength: string
  /** Regular expression for the whole answer; text only. */
  pattern: string
  patternMessage: Texts
  min: string
  max: string
  options: OptionDraft[]
  /** Null: always asked. */
  showIf: ConditionDraft | null
}

export interface FormDraft {
  fields: FieldDraft[]
  defaultCountry: string
  detailsInEvent: boolean
}

export const maxFields = 40
export const maxOptions = 50

let nextId = 1
/** The same field or option keeps its id when the page is loaded again, so it stays unfolded. */
const storedIds = new Map<string, number>()
function storedId(...path: string[]): number {
  const name = path.join('/')
  const id = storedIds.get(name) ?? nextId++
  storedIds.set(name, id)
  return id
}

export const newOption = (label: Texts = emptyTexts()): OptionDraft => ({
  id: nextId++,
  key: '',
  label,
})

export function newField(
  type: FieldType,
  label: Texts = emptyTexts(),
  required = false,
): FieldDraft {
  return {
    id: nextId++,
    key: '',
    type,
    label,
    required,
    hidden: false,
    help: emptyTexts(),
    minLength: '',
    maxLength: '',
    pattern: '',
    patternMessage: emptyTexts(),
    min: '',
    max: '',
    options: type === 'select' ? [newOption(), newOption()] : [],
    showIf: null,
  }
}

const text = (value: number | null | undefined) => (value == null ? '' : String(value))

export function formFromResponse(page: BookingPageResponse): FormDraft {
  const language = pageLanguage(page)
  const fields = page.fields.map((f): FieldDraft => ({
    id: storedId(page.id, f.key),
    key: f.key,
    type: f.type as FieldType,
    label: makeTexts((l) => (l === language ? f.label : (f.translations?.[l]?.label ?? ''))),
    required: f.required,
    hidden: f.hidden,
    help: makeTexts((l) => (l === language ? f.help : f.translations?.[l]?.help) ?? ''),
    minLength: text(f.minLength),
    maxLength: text(f.maxLength),
    pattern: f.pattern ?? '',
    patternMessage: makeTexts(
      (l) => (l === language ? f.patternMessage : f.translations?.[l]?.patternMessage) ?? '',
    ),
    min: text(f.min),
    max: text(f.max),
    options: (f.options ?? []).map((o) => ({
      id: storedId(page.id, f.key, o.key),
      key: o.key,
      label: makeTexts((l) => (l === language ? o.label : (o.translations?.[l] ?? ''))),
    })),
    showIf: null,
  }))
  page.fields.forEach(({ showIf }, i) => {
    const source = showIf && fields.find((f) => f.key === showIf.field)
    if (!source) return
    const options = source.options.filter((o) => showIf.options.includes(o.key)).map((o) => o.id)
    fields[i]!.showIf = { field: source.id, options }
  })
  return {
    fields,
    defaultCountry: page.defaultCountry ?? '',
    detailsInEvent: page.detailsInEvent,
  }
}

/** Which extra settings a field type has. */
/** The expression in use, if any. */
const patternOf = (field: FieldDraft) => (field.type === 'text' && field.pattern.trim()) || null

export const hasLength = (type: string) => type === 'text' || type === 'textarea'

/** Options with a text; empty rows are dropped when saving. */
export const usedOptions = (field: FieldDraft, language: Locale) =>
  field.type === 'select' ? field.options.filter((o) => mainText(o.label, language)) : []

/** `Straße & Nr.` → `strasse_nr`: readable, unique, valid for the api. */
export function fieldKey(label: string, used: readonly string[], fallback = 'field'): string {
  const base =
    label
      .toLowerCase()
      .replace(/ß/g, 'ss')
      .normalize('NFKD')
      .replace(/\p{M}/gu, '')
      .replace(/[^a-z0-9]+/g, '_')
      .replace(/^[^a-z]+|_+$/g, '')
      .slice(0, 34)
      .replace(/_+$/, '') || fallback
  let key = base
  for (let n = 2; used.includes(key); n++) key = `${base}_${n}`
  return key
}

/** Keys by id: kept ones, and new ones from the labels. */
function keysOf(
  items: readonly { id: number; key: string; label: Texts }[],
  language: Locale,
  fallback: string,
) {
  const used = items.map((i) => i.key).filter(Boolean)
  return new Map(
    items.map(({ id, key, label }) => {
      if (!key) used.push((key = fieldKey(mainText(label, language), used, fallback)))
      return [id, key]
    }),
  )
}

export function formRequest(form: FormDraft, language: Locale): FormPart {
  const keys = keysOf(form.fields, language, 'field')
  const optionKeys = new Map(
    form.fields.flatMap((f) => [...keysOf(usedOptions(f, language), language, 'option')]),
  )
  const fields = form.fields.map((f): BookingFieldEntry => ({
    key: keys.get(f.id)!,
    type: f.type,
    label: mainText(f.label, language),
    required: f.required,
    hidden: f.hidden,
    help: mainText(f.help, language) || null,
    translations: translationsOf(language, (l) => {
      const [label, help] = [f.label[l].trim() || null, f.help[l].trim() || null]
      const patternMessage = (patternOf(f) && f.patternMessage[l].trim()) || null
      return label || help || patternMessage ? { label, help, patternMessage } : null
    }),
    pattern: patternOf(f),
    patternMessage: (patternOf(f) && mainText(f.patternMessage, language)) || null,
    minLength: hasLength(f.type) ? number(f.minLength) : null,
    maxLength: hasLength(f.type) ? number(f.maxLength) : null,
    min: f.type === 'number' ? number(f.min) : null,
    max: f.type === 'number' ? number(f.max) : null,
    options:
      f.type === 'select'
        ? usedOptions(f, language).map((o) => ({
            key: optionKeys.get(o.id)!,
            label: mainText(o.label, language),
            translations: translationsOf(language, (l) => o.label[l].trim() || null),
          }))
        : null,
    showIf: f.showIf && {
      field: keys.get(f.showIf.field) ?? '',
      options: f.showIf.options.flatMap((id) => optionKeys.get(id) ?? []),
    },
  }))
  return {
    fields,
    defaultCountry: form.defaultCountry || null,
    detailsInEvent: form.detailsInEvent,
  }
}

/** The form as guests with `locale` see it, while it is edited: keys are ids, blanks get a name. */
export function previewFields(
  form: FormDraft,
  locale: Locale,
  language: Locale,
  unnamed: (type: FieldType) => string,
): BookingFieldEntry[] {
  return form.fields.map((f) => ({
    key: `f${f.id}`,
    type: f.type,
    label: textIn(f.label, locale, language) || unnamed(f.type),
    required: f.required,
    hidden: f.hidden,
    help: textIn(f.help, locale, language) || null,
    pattern: patternOf(f),
    patternMessage: (patternOf(f) && textIn(f.patternMessage, locale, language)) || null,
    minLength: hasLength(f.type) ? number(f.minLength) : null,
    maxLength: hasLength(f.type) ? number(f.maxLength) : null,
    min: f.type === 'number' ? number(f.min) : null,
    max: f.type === 'number' ? number(f.max) : null,
    options: usedOptions(f, language).map((o) => ({
      key: `o${o.id}`,
      label: textIn(o.label, locale, language),
    })),
    showIf: f.showIf && {
      field: `f${f.showIf.field}`,
      options: f.showIf.options.map((id) => `o${id}`),
    },
  }))
}

/** The selects a field can depend on: the ones further up. */
export const conditionSources = (fields: readonly FieldDraft[], index: number) =>
  fields.slice(0, index).filter((f) => f.type === 'select')

/** What is wrong with a field's condition, e.g. after its select was moved or removed. */
export function conditionError(
  fields: readonly FieldDraft[],
  index: number,
  language: Locale,
): PageError | null {
  const condition = fields[index]?.showIf
  if (!condition) return null
  const at = fields.findIndex((f) => f.id === condition.field && f.type === 'select')
  if (at < 0) return { key: 'conditionGone' }
  if (at >= index) return { key: 'conditionOrder' }
  const options = usedOptions(fields[at]!, language)
  return options.some((o) => condition.options.includes(o.id)) ? null : { key: 'conditionOptions' }
}

/** How many conditions lead to a field (0: always asked), for the indentation. */
export function flowDepth(fields: readonly FieldDraft[], field: FieldDraft): number {
  const above = fields.slice(0, fields.indexOf(field))
  const source = field.showIf && above.find((f) => f.id === field.showIf!.field)
  return source ? 1 + flowDepth(above, source) : 0
}

/** The page's language changed in the settings. */
export const moveForm = (form: FormDraft, from: Locale, to: Locale): FormDraft => ({
  ...form,
  fields: form.fields.map((f) => ({
    ...f,
    label: moveText(f.label, from, to),
    help: moveText(f.help, from, to),
    patternMessage: moveText(f.patternMessage, from, to),
    options: f.options.map((o) => ({ ...o, label: moveText(o.label, from, to) })),
  })),
})

/** All texts that have a main text, to count what is translated. */
export const formTexts = (form: FormDraft): Texts[] =>
  form.fields.flatMap((f) => [
    f.label,
    f.help,
    ...(patternOf(f) ? [f.patternMessage] : []),
    ...(f.type === 'select' ? f.options.map((o) => o.label) : []),
  ])

/** Errors by `fields.{id}.{member}`. */
export function validateForm(form: FormDraft, language: Locale): Record<string, PageError> {
  const errors: Record<string, PageError> = {}
  form.fields.forEach((f, i) => {
    const set = (member: string, error: PageError | null) => {
      if (error) errors[`fields.${f.id}.${member}`] ??= error
    }
    if (!mainText(f.label, language)) set('label', { key: 'required' })
    set('showIf', conditionError(form.fields, i, language))
    if (hasLength(f.type)) {
      const limit = f.type === 'text' ? 500 : 5000
      set('minLength', rangeError(f.minLength, 0, limit, { optional: true }))
      set('maxLength', rangeError(f.maxLength, 1, limit, { optional: true }))
      if (f.minLength && f.maxLength && +f.maxLength < +f.minLength)
        set('maxLength', { key: 'maxBelowMin' })
    }
    const pattern = patternOf(f)
    if (pattern && !toPattern(pattern)) set('pattern', { key: 'pattern' })
    if (f.type === 'number') {
      const [min, max] = [number(f.min), number(f.max)]
      if (Number.isNaN(min)) set('min', { key: 'required' })
      if (Number.isNaN(max)) set('max', { key: 'required' })
      if (min !== null && max !== null && max < min) set('max', { key: 'maxBelowMin' })
    }
    if (f.type === 'select') {
      const labels = usedOptions(f, language).map((o) => mainText(o.label, language))
      if (labels.length === 0 || labels.length > maxOptions || new Set(labels).size < labels.length)
        set('options', { key: 'options' })
    }
  })
  return errors
}
