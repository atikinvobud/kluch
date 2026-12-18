export const label = (code?: string) => ({
  Free: 'Свободен', Rented: 'Сдан', Archived: 'В архиве',
  Draft: 'Черновик', Invited: 'По приглашению', Scheduled: 'Запланирована', Active: 'Активна',
  Completed: 'Завершена', Cancelled: 'Отменена',
  Pending: 'Ожидает оплаты', AwaitingConfirmation: 'На подтверждении', Paid: 'Оплачено',
  New: 'Новая', Accepted: 'Принята', InProgress: 'В работе', Resolved: 'Выполнена',
  Closed: 'Закрыта', Rejected: 'Отклонена', Low: 'Низкий', Normal: 'Обычный', High: 'Высокий', Emergency: 'Аварийный',
  Landlord: 'Арендодатель', Tenant: 'Арендатор', Contract: 'Договор', Act: 'Акт', Receipt: 'Расписка',
  Addendum: 'Доп. соглашение', Other: 'Другое', TermsChange: 'Изменение условий', Extend: 'Продление', TerminateRequest: 'Запрос на завершение',
  Sent: 'Отправлено', Delivered: 'Доставлено', Read: 'Прочитано',
} as Record<string, string>)[code ?? ''] ?? code ?? '—'

export const money = (value: number) => new Intl.NumberFormat('ru-RU', {
  style: 'currency', currency: 'RUB', maximumFractionDigits: Number.isInteger(value) ? 0 : 2,
}).format(value)

export const date = (value?: string) => value ? new Intl.DateTimeFormat('ru-RU', {
  day: 'numeric', month: 'long', year: 'numeric',
}).format(new Date(value.length === 10 ? value + 'T12:00:00' : value)) : '—'

export function localDay(value = new Date()) {
  const two = (n: number) => String(n).padStart(2, '0')
  return [value.getFullYear(), two(value.getMonth() + 1), two(value.getDate())].join('-')
}

export const address = (value: { town: string; street: string; houseNumber: string; apartment?: string }) =>
  [value.town, value.street, value.houseNumber, value.apartment && 'кв. ' + value.apartment].filter(Boolean).join(', ')

export function inviteDestination(value: unknown): string {
  return typeof value === 'string' && /^\/invite\/[a-fA-F0-9]{64}$/.test(value) ? value : '/dashboard'
}
