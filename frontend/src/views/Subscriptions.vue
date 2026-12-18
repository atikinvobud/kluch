<script setup lang="ts">
import { CreditCard } from 'lucide-vue-next'
import { computed, onMounted, ref } from 'vue'
import Feedback from '../components/Feedback.vue'
import { api } from '../http'
import { date, money } from '../format'
import { useTask } from '../task'
import type { Facility } from '../types'

type Plan = { freeFacilityId?: string; pricePerFacility: number; paid: { facilityId: string; expiresAt: string }[] }
type Payment = { id: string; facilityId: string; paymentDate: string; expireDate: string; price: number }
const facilities = ref<Facility[]>([])
const plan = ref<Plan>()
const history = ref<Payment[]>([])
const free = ref('')
const selection = ref<string[]>([])
const { busy, error, notice, run } = useTask()
const available = computed(() => facilities.value.filter(f => f.status !== 'Archived'))
const amount = computed(() => selection.value.length * (plan.value?.pricePerFacility ?? 0))
let operationKey = ''
let operationPayload = ''

async function load() {
  const [objects, status, payments] = await Promise.all([
    api.get<Facility[]>('/facilities', { params: { pageSize: 100 } }), api.get<Plan>('/subscriptions'), api.get<Payment[]>('/subscriptions/history'),
  ])
  facilities.value = objects.data
  plan.value = status.data
  free.value = status.data.freeFacilityId ?? ''
  history.value = payments.data
}
onMounted(() => { void run(load) })
function expiry(id: string) { return plan.value?.paid.find(p => p.facilityId === id)?.expiresAt }
function active(id: string) { const value = expiry(id); return value != null && new Date(value).getTime() > Date.now() }
function selectFree() {
  void run(async () => {
    await api.put('/subscriptions/free-facility', { facilityId: free.value })
    selection.value = selection.value.filter(p => p !== free.value)
    await load()
  }, 'Бесплатный объект выбран.')
}
function pay() {
  const facilityIds = [...selection.value].sort()
  const key = facilityIds.join(',')
  if (!operationKey || key !== operationPayload) {
    operationKey = crypto.randomUUID()
    operationPayload = key
  }
  void run(async () => {
    await api.post('/subscriptions/test-payment', { facilityIds, idempotencyKey: operationKey })
    operationKey = ''
    selection.value = []
    await load()
  }, 'Тестовая оплата выполнена.')
}
</script>

<template>
  <header class="page-intro"><div><h1>Подписка</h1><p v-if="plan" class="subtle">Один объект бесплатно. Дополнительные — {{ money(plan.pricePerFacility) }} за объект в месяц.</p></div></header>
  <div class="stack">
    <Feedback :busy="busy" :error="error" :notice="notice" />
    <section v-if="plan" class="panel stack"><h2>Доступ к объектам</h2>
      <form v-if="available.length" class="filter" @submit.prevent="selectFree"><label>Бесплатный объект
        <select v-model="free" required><option value="">Выберите объект</option><option v-for="f in available" :key="f.id" :value="f.id">{{ f.name }}</option></select></label>
        <button class="button" :disabled="busy || free === plan.freeFacilityId">Сохранить выбор</button>
      </form>
      <p v-else class="subtle">Добавьте объект, чтобы управлять его доступом.</p>
      <form class="stack" @submit.prevent="pay">
        <ul class="rows"><li v-for="f in available" :key="f.id" class="row">
          <div><strong>{{ f.name }}</strong><p class="subtle">{{ f.id === plan.freeFacilityId ? 'Бесплатный объект' : active(f.id) ? 'Оплачено до ' + date(expiry(f.id)) : 'Только чтение' }}</p></div>
          <label v-if="f.id !== plan.freeFacilityId" class="flex items-center gap-2"><input v-model="selection" type="checkbox" :value="f.id" /> {{ active(f.id) ? 'Продлить' : 'Активировать' }}</label>
        </li></ul>
        <template v-if="available.some(f => f.id !== plan?.freeFacilityId)">
          <p class="subtle">Тестовая оплата — реальные деньги не списываются.</p>
          <div><button class="button primary" :disabled="busy || !selection.length"><CreditCard :size="17" /> Тестовая оплата · {{ money(amount) }}</button></div>
        </template>
      </form>
    </section>
    <section class="panel stack"><h2>История тестовых оплат</h2>
      <p v-if="!history.length && !busy" class="subtle">Тестовых оплат пока нет.</p>
      <ul class="rows"><li v-for="p in history" :key="p.id" class="row">
        <div><strong>{{ facilities.find(f => f.id === p.facilityId)?.name || 'Объект из истории' }}</strong><p class="subtle">{{ date(p.paymentDate) }} · до {{ date(p.expireDate) }}</p></div>
        <span>{{ money(p.price) }}</span></li></ul>
    </section>
  </div>
</template>
