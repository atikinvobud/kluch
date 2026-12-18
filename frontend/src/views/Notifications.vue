<script setup lang="ts">
import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr'
import { Bell } from 'lucide-vue-next'
import { onMounted, onUnmounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import Feedback from '../components/Feedback.vue'
import { api } from '../http'
import { date } from '../format'
import type { NotificationItem } from '../types'
import { useSession } from '../session'
import { useTask } from '../task'

const profile = useSession()
const router = useRouter()
const rows = ref<NotificationItem[]>([])
const unread = ref(false)
const category = ref('')
const page = ref(1)
const { busy, error, run } = useTask()
const categories = [['Rental','Аренда'],['Chat','Сообщения'],['Document','Документы'],['Payment','Платежи'],['Request','Заявки'],['Subscription','Подписка']]
const hub = new HubConnectionBuilder().withUrl('/hubs/notifications', { accessTokenFactory: () => profile.token })
  .configureLogging(LogLevel.None).withAutomaticReconnect().build()

async function load() {
  rows.value = (await api.get<NotificationItem[]>('/users/notifications', {
    params: { unreadOnly: unread.value, category: category.value || undefined, page: page.value, pageSize: 30 },
  })).data
}
hub.on('NotificationCreated', () => { if (!busy.value) void run(load) })
hub.onreconnected(() => run(load))
onMounted(() => { void run(load); void hub.start().catch(() => {}) })
onUnmounted(() => { void hub.stop() })

function change(next = 1) { page.value = next; void run(load) }

function destination(item: NotificationItem) {
  if (item.targetType === 'Chat') return '/messages/' + item.targetId
  if (item.targetType === 'Request') return '/requests/' + item.targetId
  if (item.targetType === 'Payment') return '/payments?rental=' + item.rentalId
  if (item.targetType === 'Document') return '/documents?rental=' + item.rentalId
  if (item.targetType === 'Subscription') return '/subscriptions'
  return item.rentalId ? '/rentals/' + item.rentalId : '/dashboard'
}

function mark(item?: NotificationItem, open = false) {
  void run(async () => {
    if (!item || !item.readAt) await api.post('/users/notifications/' + (item ? item.id + '/read' : 'read-all'))
    if (item && open) await router.push(destination(item))
    else await load()
  })
}
</script>

<template>
  <header class="page-intro"><div><h1>Уведомления</h1></div>
    <button v-if="rows.some(n => !n.readAt)" class="button" :disabled="busy" @click="mark()">Прочитать все</button></header>
  <section class="panel stack">
    <div class="filter"><label>Категория<select v-model="category" @change="change()"><option value="">Все категории</option>
      <option v-for="[key, text] in categories" :key="key" :value="key">{{ text }}</option></select></label>
      <label class="flex items-center gap-2"><input v-model="unread" type="checkbox" @change="change()" /> Только непрочитанные</label>
    </div>
    <Feedback :busy="busy" :error="error" />
    <ul class="rows"><li v-for="item in rows" :key="item.id" class="row">
      <div><button type="button" class="text-start" :disabled="busy" @click="mark(item, true)"><strong>{{ item.title }}</strong></button>
        <p class="subtle">{{ date(item.createdAt) }}</p></div>
      <button v-if="!item.readAt" class="button" :disabled="busy" @click="mark(item)">Прочитано</button></li></ul>
    <div v-if="!rows.length && !busy" class="empty"><Bell class="mx-auto" :size="26" /><p>Уведомлений пока нет.</p></div>
    <div v-if="page > 1 || rows.length === 30" class="actions">
      <button class="button" :disabled="busy || page === 1" @click="change(page - 1)">Назад</button>
      <button class="button" :disabled="busy || rows.length < 30" @click="change(page + 1)">Дальше</button>
    </div>
  </section>
</template>
