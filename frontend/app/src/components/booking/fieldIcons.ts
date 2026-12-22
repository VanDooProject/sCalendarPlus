import {
  AlignLeft,
  BadgePercent,
  Calendar,
  Hash,
  Link,
  ListChecks,
  Mail,
  MapPin,
  Paperclip,
  Phone,
  Receipt,
  SquareCheck,
  Type,
} from '@lucide/vue'
import type { FieldType } from '@/lib/bookingForm'

export const fieldIcons: Record<FieldType, typeof Type> = {
  text: Type,
  textarea: AlignLeft,
  email: Mail,
  phone: Phone,
  address: MapPin,
  billing_address: Receipt,
  number: Hash,
  date: Calendar,
  url: Link,
  select: ListChecks,
  checkbox: SquareCheck,
  vat_id: BadgePercent,
  file: Paperclip,
}
