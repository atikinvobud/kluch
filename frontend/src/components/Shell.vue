<script setup lang="ts">
import { Bell, Building2, CalendarDays, ChartNoAxesCombined, CircleUserRound, House, ClipboardCheck, CreditCard,
  Files, KeyRound, LayoutGrid, LogOut, Menu, MessageCircle, ReceiptText, UsersRound, WalletCards, X } from 'lucide-vue-next'
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr'
import { useRoute, useRouter } from 'vue-router'
import Brand from './Brand.vue'
import Feedback from './Feedback.vue'
import { api, refresh } from '../http'
import { useSession } from '../session'
import { label } from '../format'
import { useTask } from '../task'

const session = useSession()
const route = useRoute()
const router = useRouter()
const expanded = ref(false)
const count = ref(0)
const task = useTask()
const sections = [
  { path: '/dashboard', text: 'Обзор', icon: LayoutGrid },
  { path: '/facilities', text: 'Объекты', icon: Building2 },
  { path: '/rentals', text: 'Аренда', icon: KeyRound },
  { path: '/tenants', text: 'Жильцы', icon: UsersRound, owner: true },
  { path: '/messages', text: 'Сообщения', icon: MessageCircle },
  { path: '/requests', text: 'Заявки', icon: ClipboardCheck },
  { path: '/documents', text: 'Документы', icon: Files },
  { path: '/payments', text: 'Платежи', icon: WalletCards },
  { path: '/calendar', text: 'Календарь', icon: CalendarDays },
  { path: '/analytics', text: 'Аналитика', icon: ChartNoAxesCombined, owner: true },
  { path: '/reports', text: 'Отчёты', icon: ReceiptText, owner: true },
  { path: '/subscriptions', text: 'Подписка', icon: CreditCard, owner: true },
]
const menu = computed(() => sections.filter(item => !item.owner || session.landlord))
const initials = computed(() => (session.profile?.name.slice(0, 1) ?? '') + (session.profile?.surname.slice(0, 1) ?? ''))
watch(() => route.path, () => { expanded.value = false })
const hub = new HubConnectionBuilder().withUrl('/hubs/notifications', {
  accessTokenFactory: () => session.token,
}).configureLogging(LogLevel.None).withAutomaticReconnect().build()

async function loadCount() {
  try {
    count.value = (await api.get<{ count: number }>('/users/notifications/unread-count')).data.count
  } catch { count.value = 0 }
}

let reconnect: number | undefined
let closed = false
async function connect() {
  try {
    await hub.start()
    await loadCount()
  } catch {
    if (!closed) reconnect = window.setTimeout(connect, 5000)
  }
}
hub.on('UnreadCountChanged', (value: { count: number }) => { count.value = value.count })
hub.onreconnected(loadCount)
hub.onclose(async () => {
  if (!closed && await refresh()) void connect()
})

onMounted(() => { void loadCount(); void connect() })
onUnmounted(() => { closed = true; window.clearTimeout(reconnect); void hub.stop() })

async function logout() {
  await task.run(async () => {
    await session.signOut()
    await router.replace('/login')
  })
}
</script>

<template>
  <div class="workspace">
    <a class="skip" href="#content">Перейти к содержимому</a>
    <button v-if="expanded" type="button" class="drawer-shade" aria-label="Закрыть меню" @click="expanded = false" />
    <aside class="sidebar" :class="{ 'sidebar-open': expanded }">
      <RouterLink class="sidebar-brand" to="/dashboard" aria-label="Ключник, обзор"><Brand /></RouterLink>
      <nav aria-label="Разделы">
        <RouterLink v-for="item in menu" :key="item.path" :to="item.path" :title="item.text" class="nav-link"
          :class="{ 'nav-current': route.path === item.path || route.path.startsWith(item.path + '/') }">
          <component :is="item.icon" :size="18" aria-hidden="true" /><span class="nav-label">{{ item.text }}</span>
        </RouterLink>
      </nav>
      <div class="sidebar-footer">
        <RouterLink to="/profile" class="nav-link" title="Профиль"><CircleUserRound :size="18" aria-hidden="true" /><span class="nav-label">Профиль</span></RouterLink>
        <button class="nav-link" type="button" title="Выйти" :disabled="task.busy.value" @click="logout"><LogOut :size="18" aria-hidden="true" /><span class="nav-label">Выйти</span></button>
      </div>
    </aside>
    <div class="content">
      <header class="topbar">
        <button class="icon-button mobile-menu" type="button" aria-label="Меню" :aria-expanded="expanded" @click="expanded = !expanded">
          <X v-if="expanded" :size="22" /><Menu v-else :size="22" />
        </button>
        <span class="top-title">{{ route.meta.title }}</span>
        <div class="top-actions">
          <RouterLink class="icon-button bell" to="/notifications" :aria-label="'Уведомления, непрочитанных ' + count">
            <Bell :size="20" aria-hidden="true" /><span v-if="count" class="bubble">{{ count > 99 ? '99+' : count }}</span>
          </RouterLink>
          <RouterLink class="account" to="/profile">
            <span class="avatar" aria-hidden="true"><KeyRound v-if="session.profile?.avatar === 'key'" :size="17" /><House v-else-if="session.profile?.avatar === 'house'" :size="17" /><CircleUserRound v-else-if="session.profile?.avatar === 'person'" :size="17" /><template v-else>{{ initials }}</template></span>
            <span class="account-copy"><strong>{{ session.profile?.name }}</strong><small>{{ label(session.profile?.role) }}</small></span>
          </RouterLink>
        </div>
      </header>
      <main id="content" class="main">
        <Feedback :error="task.error.value" />
        <slot />
      </main>
    </div>
  </div>
</template>
