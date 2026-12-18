import axios from 'axios'
import type { Session } from './types'

const prefix = '/api/v1'
const cookies = axios.create({ baseURL: prefix, withCredentials: true, timeout: 8000 })
export const api = axios.create({ baseURL: prefix, withCredentials: true, timeout: 30000 })

let readToken: () => string = () => ''
let acceptSession: (session: Session | null) => void = () => {}
let pendingRefresh: Promise<boolean> | undefined

export function configureSession(read: () => string, receive: (session: Session | null) => void) {
  readToken = read
  acceptSession = receive
}

export function refresh() {
  pendingRefresh ??= cookies.post<Session>('/users/auth/refresh').then(
    ({ data }) => { acceptSession(data); return true },
    () => { acceptSession(null); return false },
  ).finally(() => { pendingRefresh = undefined })
  return pendingRefresh
}

api.interceptors.request.use(config => {
  const token = readToken()
  if (token) config.headers.Authorization = 'Bearer ' + token
  return config
})

api.interceptors.response.use(undefined, async error => {
  const config = error.config
  if (error.response?.status !== 401 || !config || config.authRetried ||
      (config.url?.startsWith('/users/auth/') && config.url !== '/users/auth/logout')) throw error

  const prior = config.headers.Authorization
  config.authRetried = true
  if (readToken() && prior !== 'Bearer ' + readToken()) return api(config)
  if (await refresh()) return api(config)
  throw error
})

export function description(error: unknown): string {
  if (!axios.isAxiosError(error)) return 'Не удалось выполнить действие.'
  const body = error.response?.data
  if (body?.errors) {
    return 'Проверьте обязательные поля, формат и допустимую длину значений.'
  }
  if (typeof body?.title === 'string' && /[А-Яа-яЁё]/.test(body.title)) return body.title
  switch (error.response?.status) {
    case 400: case 422: return 'Проверьте введённые данные.'
    case 401: return 'Проверьте данные для входа или войдите снова.'
    case 403: return 'Действие недоступно для вашей роли или состояния аренды.'
    case 404: return 'Ресурс недоступен.'
    case 409: return 'Данные изменились. Обновите страницу и повторите действие.'
    case 413: return 'Файл превышает допустимый размер.'
    case 429: return 'Слишком много запросов. Повторите через минуту.'
    case 503: return 'Сервис временно недоступен. Повторите позже.'
    default: return 'Не удалось связаться с сервисом.'
  }
}

export async function upload(path: string, file: File, category?: string) {
  const form = new FormData()
  form.append('file', file)
  if (category) form.append('category', category)
  return api.post(path, form)
}

export async function download(path: string, name: string) {
  const { data } = await api.get<Blob>(path, { responseType: 'blob' })
  const url = URL.createObjectURL(data)
  const link = document.createElement('a')
  link.href = url
  link.download = name
  link.click()
  window.setTimeout(() => URL.revokeObjectURL(url), 1000)
}


