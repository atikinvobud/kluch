<script setup lang="ts">
import { Building2, ClipboardList, CreditCard, KeyRound, MessageCircle, Plus, WalletCards } from 'lucide-vue-next'
import { onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import Feedback from '../components/Feedback.vue'
import IncomeChart from '../components/IncomeChart.vue'
import { api } from '../http'
import { date, label, money } from '../format'
import { useSession } from '../session'
import { useTask } from '../task'
import type { Charge, Rental } from '../types'

type OwnerModel = { facilities: number; rented: number; free: number; openRequests: number; expected: number; received: number; unread: number;
  chart: { month: string; expected: number; received: number }[] }
type TenantModel = { rentals: Rental[]; openRequests: number; unread: number; documents: number; archived: number; next?: Charge }
const session = useSession()
const route = useRoute()
const owner = ref<OwnerModel>()
const tenant = ref<TenantModel>()
const { busy, error, run } = useTask()
onMounted(() => {
  void run(async () => {
    if (session.landlord) owner.value = (await api.get<OwnerModel>('/dashboard/landlord')).data
    else tenant.value = (await api.get<TenantModel>('/dashboard/tenant')).data
  })
})
</script>

<template>
  <div class="stack">
    <div v-if="route.path === '/dashboard'" class="hero flex flex-wrap items-end justify-between gap-5">
      <div><h1>Здравствуйте, {{ session.profile?.name }}</h1><p class="subtle">{{ session.landlord ? 'Состояние ваших объектов и платежей' : 'Текущая аренда, платежи и заявки' }}</p></div>
      <RouterLink v-if="session.landlord" class="button relative z-1" to="/facilities/new"><Plus :size="17" /> Добавить объект</RouterLink>
      <RouterLink v-else class="button relative z-1" to="/rentals"><KeyRound :size="17" /> Моя аренда</RouterLink>
    </div>
    <header v-else class="page-intro"><div><h1>Аналитика</h1><p class="subtle">Начисления и подтверждённые платежи по месяцам.</p></div>
      <RouterLink class="button primary" to="/reports">Выгрузить отчёт</RouterLink></header>
    <Feedback :busy="busy" :error="error" />
    <template v-if="owner">
      <div class="grid-three metric-cards">
        <RouterLink class="card-link" to="/facilities"><Building2 :size="19" /><p class="subtle mt-2">Объекты</p>
          <p class="metric">{{ owner.facilities }}</p><p class="subtle">{{ owner.rented }} сдано · {{ owner.free }} свободно</p></RouterLink>
        <RouterLink class="card-link" to="/payments"><WalletCards :size="19" /><p class="subtle mt-2">Получено за месяц</p>
          <p class="metric">{{ money(owner.received) }}</p><p class="subtle">Начислено {{ money(owner.expected) }}</p></RouterLink>
        <RouterLink class="card-link" to="/facilities?status=Rented"><KeyRound :size="19" /><p class="subtle mt-2">Сдано объектов</p>
          <p class="metric">{{ owner.rented }}</p></RouterLink>
      </div>
      <div class="grid dashboard-charts"><section class="panel stack"><div class="actions justify-between"><h2>Поступления по месяцам</h2><RouterLink to="/reports">Отчёты</RouterLink></div>
        <IncomeChart v-if="owner.chart.some(month => month.expected || month.received)" :values="owner.chart" />
        <p v-else class="empty">График появится после первого начисления.</p>
      </section>
        <section class="panel stack">
          <h2>Недвижимость</h2>
          <div class="occupancy-ring" :style="{ '--occupied': (owner.facilities ? 100 * owner.rented / owner.facilities : 0) + '%' }" aria-hidden="true"><strong>{{ owner.facilities }}</strong></div>
          <p class="subtle">Сдано {{ owner.rented }} · Свободно {{ owner.free }}</p>
        </section>
      </div>
      <RouterLink class="card-link" to="/requests"><ClipboardList class="inline" :size="18" /> Открытые заявки · {{ owner.openRequests }}</RouterLink>
      <RouterLink class="card-link" to="/messages"><MessageCircle class="inline" :size="18" /> Сообщения · {{ owner.unread }} непрочитанных</RouterLink>
    </template>
    <template v-if="tenant">
      <div class="grid-three metric-cards">
        <RouterLink class="card-link" :to="{ path: '/payments', query: { rental: tenant.next?.rentalId } }"><CreditCard :size="19" /><p class="subtle mt-2">Ближайший платёж</p>
          <p class="metric">{{ tenant.next ? money(tenant.next.amount) : '—' }}</p><p class="subtle">{{ tenant.next ? date(tenant.next.dueDate) + ' · ' + label(tenant.next.status) : 'Неоплаченных начислений нет' }}</p></RouterLink>
        <RouterLink class="card-link" to="/requests"><ClipboardList :size="19" /><p class="subtle mt-2">Открытые заявки</p><p class="metric">{{ tenant.openRequests }}</p></RouterLink>
        <RouterLink class="card-link" to="/messages"><MessageCircle :size="19" /><p class="subtle mt-2">Непрочитанные сообщения</p><p class="metric">{{ tenant.unread }}</p></RouterLink>
      </div>
      <section class="panel stack">
        <h2>Моя аренда</h2>
        <ul class="rows"><li v-for="r in tenant.rentals" :key="r.id" class="row"><div><RouterLink :to="'/rentals/' + r.id"><strong>{{ r.facilityName }}</strong></RouterLink>
          <p class="subtle">До {{ date(r.endDate) }} · {{ money(r.monthlyPrice) }} / мес.</p></div><span class="badge" :data-state="r.status">{{ label(r.status) }}</span></li></ul>
        <p v-if="!tenant.rentals.length" class="empty">Активной аренды пока нет. Для подключения откройте приглашение от арендодателя.</p>
        <div class="actions"><RouterLink class="button" to="/documents">Документы · {{ tenant.documents }}</RouterLink>
          <RouterLink class="button" to="/rentals">История · {{ tenant.archived }}</RouterLink></div>
      </section>
    </template>
  </div>
</template>
