<script setup lang="ts">
import { HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr'
import { ArrowLeft, Download, MessageCircle, Paperclip, Search, Send } from 'lucide-vue-next'
import { computed, nextTick, onMounted, onUnmounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import ImagePreview from '../components/ImagePreview.vue'
import Feedback from '../components/Feedback.vue'
import { api, description, download, refresh } from '../http'
import { label } from '../format'
import { useSession } from '../session'
import { useTask } from '../task'
import type { Attachment, Rental } from '../types'

interface ChatItem { id: string; rentalId: string; name: string; active: boolean; writable?: boolean; unread: number }
interface Message {
  id: string; chatId: string; senderId?: string; text?: string; kind: string; sendDate: string; status: string
  replyToMessageId?: string; isDeleted: boolean; files: Attachment[]; reactions: { userId: string; emoji: string }[]
}
interface MessagePage { items: Message[]; nextCursor?: string }

const session = useSession()
const route = useRoute()
const id = computed(() => typeof route.params.id === 'string' ? route.params.id : '')
const chats = ref<ChatItem[]>([])
const names = ref(new Map<string, string>())
const messages = ref<Message[]>([])
const pinned = ref<Message[]>([])
const cursor = ref<string>()
const text = ref('')
const query = ref('')
const searching = ref(false)
const reply = ref<Message>()
const edit = ref<Message>()
const file = ref<File>()
const input = ref<HTMLInputElement>()
const log = ref<HTMLElement>()
const typing = ref(false)
const connection = ref(false)
const chat = computed(() => chats.value.find(c => c.id === id.value))
const writable = computed(() => chat.value?.active && chat.value.writable !== false)
const { busy, error, notice, run } = useTask()
const emojis = ['👍', '❤️', '😊']
let clientId = ''
let timer: number | undefined
let typingTimer: number | undefined
let keepTrying: number | undefined
let closed = false
let joined = ''
const hub = new HubConnectionBuilder().withUrl('/hubs/chat', { accessTokenFactory: () => session.token })
  .configureLogging(LogLevel.None).withAutomaticReconnect().build()

async function loadChats() {
  const { data } = await api.get<ChatItem[]>('/chats', { params: { pageSize: 100 } })
  chats.value = data
}

async function join(target: string) {
  if (hub.state !== HubConnectionState.Connected || target === joined) return
  if (joined) { await hub.invoke('LeaveChat', joined); joined = '' }
  if (target && chat.value?.id === target) {
    await hub.invoke('JoinChat', target)
    joined = target
  }
}

async function open(append = false) {
  if (!id.value || !chat.value) { await join(''); return }
  const key = id.value
  const response = await api.get<MessagePage>('/chats/' + key + '/messages', {
    params: { cursor: append ? cursor.value : undefined },
  })
  if (key !== id.value) return
  cursor.value = response.data.nextCursor
  const fresh = [...response.data.items].reverse()
  messages.value = append ? [...fresh, ...messages.value] : fresh
  pinned.value = (await api.get<Message[]>('/chats/' + key + '/pins')).data
  await join(key)
  if (!append) void scrollEnd()
  if (writable.value && document.visibilityState === 'visible') await acknowledge(fresh)
}

async function acknowledge(items: Message[]) {
  for (const m of items) {
    if (!m.senderId || m.senderId === session.profile?.id || m.status === 'Read') continue
    try {
      if (m.status === 'Sent') await api.post('/chats/' + m.chatId + '/messages/' + m.id + '/delivered')
      await api.post('/chats/' + m.chatId + '/messages/' + m.id + '/read')
    } catch { return }
  }
  await loadChats()
}

async function scrollEnd() {
  await nextTick()
  if (log.value) log.value.scrollTop = log.value.scrollHeight
}

function sync(m: Message) {
  if (m.chatId !== id.value || searching.value) return
  const index = messages.value.findIndex(p => p.id === m.id)
  if (m.isDeleted) { if (index >= 0) messages.value.splice(index, 1); return }
  if (index >= 0) messages.value.splice(index, 1, m)
  else { messages.value.push(m); void scrollEnd() }
}

hub.on('MessageCreated', (m: Message) => {
  sync(m)
  if (m.chatId === id.value && writable.value && document.visibilityState === 'visible') void acknowledge([m]).catch(() => {})
})
hub.on('MessageUpdated', sync)
hub.on('MessageDeleted', sync)
hub.on('StatusChanged', ({ messageId, status }: { messageId: string; status: string }) => {
  const m = messages.value.find(x => x.id === messageId)
  if (m) m.status = status
})
hub.on('TypingChanged', ({ chatId, typing: state }: { chatId: string; typing: boolean }) => {
  if (chatId !== id.value) return
  typing.value = state
  window.clearTimeout(typingTimer)
  typingTimer = window.setTimeout(() => { typing.value = false }, 2500)
})
for (const event of ['ReactionChanged', 'PinChanged', 'ChatClosed']) hub.on(event, () => {
  if (!searching.value && !busy.value) void run(async () => { await loadChats(); await open() })
})

async function connect() {
  if (closed) return
  try {
    await hub.start()
    connection.value = true
    if (id.value) await join(id.value)
  } catch {
    connection.value = false
    if (!closed) keepTrying = window.setTimeout(connect, 5000)
  }
}
hub.onreconnecting(() => { connection.value = false; joined = '' })
hub.onreconnected(async () => {
  connection.value = true
  joined = ''
  if (!closed) await run(async () => { await loadChats(); await open() })
})
hub.onclose(async () => {
  connection.value = false
  joined = ''
  if (!closed && await refresh()) void connect()
})

function visible() {
  if (document.visibilityState === 'visible' && writable.value) void acknowledge(messages.value).catch(() => {})
}

onMounted(() => {
  document.addEventListener('visibilitychange', visible)
  void run(async () => {
    await loadChats()
    const { data } = await api.get<Rental[]>('/rentals', { params: { pageSize: 100 } })
    names.value = new Map(data.map(r => [r.id, r.facilityName]))
    await open()
  }).finally(connect)
})
watch(id, () => {
  messages.value = []
  pinned.value = []
  cursor.value = undefined
  text.value = ''
  query.value = ''
  searching.value = false
  reply.value = undefined
  edit.value = undefined
  file.value = undefined
  clientId = ''
  void run(async () => { await loadChats(); await open() })
})
onUnmounted(() => {
  closed = true
  document.removeEventListener('visibilitychange', visible)
  window.clearTimeout(timer)
  window.clearTimeout(typingTimer)
  window.clearTimeout(keepTrying)
  void hub.stop()
})

function sendTyping() {
  if (hub.state !== HubConnectionState.Connected || !id.value) return
  if (timer === undefined) void hub.invoke('Typing', id.value, true).catch(() => {})
  window.clearTimeout(timer)
  const target = id.value
  timer = window.setTimeout(() => {
    timer = undefined
    void hub.invoke('Typing', target, false).catch(() => {})
  }, 1000)
}

function search() {
  void run(async () => {
    searching.value = query.value.trim().length > 0
    if (!searching.value) await open()
    else messages.value = (await api.get<Message[]>('/chats/' + id.value + '/messages/search', { params: { q: query.value.trim() } })).data.reverse()
  })
}

function submit() {
  void run(async () => {
    const path = '/chats/' + id.value + '/messages'
    if (edit.value) {
      const { data } = await api.patch<Message>(path + '/' + edit.value.id, { text: text.value })
      sync(data)
    } else {
      clientId ||= crypto.randomUUID()
      const payload = { text: text.value, replyToId: reply.value?.id, clientMessageId: clientId }
      if (file.value) {
        const multipart = new FormData()
        multipart.append('file', file.value)
        multipart.append('text', text.value)
        multipart.append('clientMessageId', clientId)
        if (reply.value) multipart.append('replyToId', reply.value.id)
        sync((await api.post<Message>(path, multipart)).data)
      } else sync((await api.post<Message>(path, payload)).data)
    }
    text.value = ''
    file.value = undefined
    reply.value = undefined
    edit.value = undefined
    clientId = ''
    if (input.value) input.value.value = ''
  })
}

function beginEdit(message: Message) {
  edit.value = message
  text.value = message.text ?? ''
  reply.value = undefined
  file.value = undefined
}

function remove(message: Message) {
  if (!window.confirm('Удалить сообщение?')) return
  void run(async () => { sync((await api.delete<Message>('/chats/' + id.value + '/messages/' + message.id)).data); await open() })
}

function pin(message: Message) {
  const path = '/chats/' + id.value + '/pins/' + message.id
  void run(async () => {
    if (pinned.value.some(m => m.id === message.id)) await api.delete(path)
    else await api.put(path)
    await open()
  })
}

function react(message: Message, emoji: string) {
  const path = '/chats/' + id.value + '/messages/' + message.id + '/reactions'
  void run(async () => {
    if (message.reactions.some(r => r.userId === session.profile?.id && r.emoji === emoji))
      await api.delete(path, { params: { emoji } })
    else await api.put(path, { emoji })
    await open()
  })
}

function selectFile(event: Event) { file.value = (event.target as HTMLInputElement).files?.[0] }
function clearEdit() { edit.value = undefined; reply.value = undefined; text.value = '' }
function fileError(e: unknown) { error.value = description(e) }
</script>

<template>
  <header class="page-intro"><div><h1>Сообщения</h1><p class="subtle">Переписка по каждому периоду аренды.</p></div></header>
  <Feedback :busy="busy" :error="error" :notice="notice" />
  <div class="grid chat-grid">
    <aside class="panel dialog-list stack" :class="{ 'max-sm:hidden': id }" aria-label="Список чатов">
      <h2>Диалоги</h2>
      <RouterLink v-for="item in chats" :key="item.id" class="card-link"
        :to="'/messages/' + item.id" :aria-current="id === item.id ? 'page' : undefined">
        <strong>{{ names.get(item.rentalId) || item.name }}</strong>
        <p class="subtle">{{ item.active ? 'Активная аренда' : 'История' }}<span v-if="item.unread"> · {{ item.unread }} непрочитанных</span></p>
      </RouterLink>
      <p v-if="!chats.length && !busy" class="subtle">Диалоги появляются после начала аренды.</p>
    </aside>
    <section v-if="chat" class="panel stripes stripes-blue stack">
      <div class="actions justify-between">
        <RouterLink to="/messages" class="button sm:hidden"><ArrowLeft :size="17" /> Диалоги</RouterLink>
        <h2>{{ names.get(chat.rentalId) || chat.name }}</h2>
        <span class="badge">{{ writable ? (connection ? 'На связи' : 'Подключение') : 'Только чтение' }}</span>
      </div>
      <form class="filter" @submit.prevent="search">
        <label class="grow">Поиск по тексту<input v-model.trim="query" type="search" maxlength="100" /></label>
        <button class="button" :disabled="busy"><Search :size="17" /> Найти</button>
      </form>
      <details v-if="pinned.length"><summary>Закреплённые · {{ pinned.length }}</summary>
        <ul class="rows"><li v-for="m in pinned" :key="m.id" class="row">{{ m.text || m.files[0]?.originalFileName }}</li></ul></details>
      <div v-if="cursor && !searching"><button class="button" :disabled="busy" @click="run(() => open(true))">Загрузить предыдущие</button></div>
      <div ref="log" class="chat-log" aria-label="История сообщений" role="log">
        <p v-if="!messages.length" class="subtle">{{ searching ? 'Сообщений по запросу нет.' : 'Сообщений пока нет.' }}</p>
        <article v-for="m in messages" :key="m.id" :class="['message', m.senderId === session.profile?.id && 'message-own', m.kind === 'System' && 'message-system']">
          <div v-if="m.replyToMessageId" class="reply-note">{{ messages.find(message => message.id === m.replyToMessageId)?.text || 'Ответ на сообщение' }}</div>
          <p v-if="m.text" class="with-breaks">{{ m.text }}</p>
          <div v-for="attachment in m.files" :key="attachment.id">
          <ImagePreview v-if="attachment.contentType.startsWith('image/')" :path="'/chats/' + id + '/files/' + attachment.id + '/download'" :alt="attachment.originalFileName" class="mb-2 max-h-56 max-w-full" />
          <button class="button" type="button"
            @click="download('/chats/' + id + '/files/' + attachment.id + '/download', attachment.originalFileName).catch(fileError)"><Download :size="16" />{{ attachment.originalFileName }}</button></div>
          <p v-if="m.reactions.length" class="message-meta">{{ m.reactions.map(r => r.emoji).join(' ') }}</p>
          <div class="message-meta">
            <time :datetime="m.sendDate">{{ new Date(m.sendDate).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' }) }}</time>
            <span v-if="m.senderId === session.profile?.id">{{ label(m.status) }}</span>
          </div>
          <details v-if="writable && m.kind !== 'System'" class="mt-1">
            <summary class="subtle">Действия</summary>
            <div class="actions mt-1">
              <button class="button" :disabled="busy" @click="reply = m; edit = undefined">Ответить</button>
              <button class="button" :disabled="busy" @click="pin(m)">{{ pinned.some(p => p.id === m.id) ? 'Открепить' : 'Закрепить' }}</button>
              <button v-for="emoji in emojis" :key="emoji" class="button" :aria-label="'Реакция ' + emoji" :disabled="busy" @click="react(m, emoji)">{{ emoji }}</button>
              <button v-if="m.senderId === session.profile?.id" class="button" @click="beginEdit(m)">Изменить</button>
              <button v-if="m.senderId === session.profile?.id" class="button danger" :disabled="busy" @click="remove(m)">Удалить</button>
            </div>
          </details>
        </article>
      </div>
      <p v-if="typing" class="subtle" role="status">Собеседник печатает…</p>
      <form v-if="writable" class="stack" @submit.prevent="submit">
        <div v-if="reply || edit" class="line-item actions"><span>{{ edit ? 'Редактирование сообщения' : 'Ответ: ' + (reply?.text || 'вложение') }}</span><button class="button" type="button" @click="clearEdit">Отмена</button></div>
        <label>Сообщение<textarea v-model="text" maxlength="4000" :required="!file" rows="2" @input="sendTyping" /></label>
        <div class="actions justify-between">
          <label v-if="!edit" class="grow"><span><Paperclip class="inline" :size="15" /> Вложение</span><input ref="input" type="file" accept=".pdf,.docx,.jpg,.jpeg,.png" @change="selectFile" /></label>
          <button class="button primary self-end" :disabled="busy || (!text.trim() && !file)"><Send :size="16" />{{ edit ? 'Сохранить' : 'Отправить' }}</button>
        </div>
      </form>
    </section>
    <section v-else class="panel empty"><MessageCircle class="mx-auto" :size="28" /><p>{{ id ? 'Этот диалог ещё готовится или недоступен.' : 'Выберите диалог.' }}</p>
      <button v-if="id" class="button" :disabled="busy" @click="run(async () => { await loadChats(); await open() })">Обновить</button></section>
  </div>
</template>
