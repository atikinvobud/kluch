<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import Feedback from '../components/Feedback.vue'
import FilesPanel from '../components/FilesPanel.vue'
import { api } from '../http'
import { date, money, label } from '../format'
import type { Charge, Facility, Rental } from '../types'
import { useSession } from '../session'
import { useTask } from '../task'

const route = useRoute()
const router = useRouter()
const session = useSession()
const isPayment = computed(() => route.path === '/payments')
const rentals = ref<Rental[]>([])
const facilities = ref<Facility[]>([])
const rentalId = ref('')
const facilityId = ref('')
const charges = ref<Charge[]>([])
const writable = ref(false)
const rental = computed(() => rentals.value.find(r => r.id === rentalId.value))
const { busy, error, run } = useTask()

async function loadRecord() {
  charges.value = []
  if (rental.value) {
    if (isPayment.value) charges.value = (await api.get<Charge[]>('/rentals/' + rentalId.value + '/rent-charges', { params: { pageSize: 100 } })).data
  }
  const fId = facilityId.value || rental.value?.facilityId
  writable.value = session.landlord && fId
    ? (await api.get<{ writable: boolean }>('/subscriptions/facilities/' + fId + '/entitlement')).data.writable
    : !!rental.value && (await api.get<Rental>('/rentals/' + rental.value.id)).data.writable === true
}

async function load() {
  rentals.value = (await api.get<Rental[]>('/rentals', { params: { pageSize: 100 } })).data.filter(r => r.renterId)
  facilities.value = !isPayment.value && session.landlord
    ? (await api.get<Facility[]>('/facilities', { params: { pageSize: 100 } })).data : []
  rentalId.value = rentals.value.find(r => r.id === route.query.rental)?.id ?? rentals.value[0]?.id ?? ''
  facilityId.value = facilities.value.find(f => f.id === route.query.facility)?.id ?? ''
  if (facilityId.value) rentalId.value = ''
  await loadRecord()
}

function change() {
  void router.replace({ query: facilityId.value ? { facility: facilityId.value } : { rental: rentalId.value || undefined } })
}
watch(() => route.fullPath, () => { void run(load) }, { immediate: true })

function act(charge: Charge, action: 'mark-paid' | 'confirm' | 'reject') {
  void run(async () => { await api.post('/rent-charges/' + charge.id + '/' + action); await loadRecord() })
}
</script>

<template>
  <header class="page-intro"><div><h1>{{ isPayment ? 'Платежи' : 'Документы' }}</h1>
    <p class="subtle">{{ isPayment ? 'Начисления за аренду. Денежные переводы происходят вне Ключника.' : 'Общие документы доступны участникам своего периода аренды.' }}</p></div></header>
  <div class="stack">
    <div class="filter">
      <label>Период аренды<select v-model="rentalId" @change="facilityId = ''; change()">
        <option value="">Выберите период</option><option v-for="r in rentals" :key="r.id" :value="r.id">{{ r.facilityName }} · {{ date(r.startDate) }}</option></select></label>
      <label v-if="facilities.length">Личные документы объекта<select v-model="facilityId" @change="rentalId = ''; change()">
        <option value="">Выберите объект</option><option v-for="f in facilities" :key="f.id" :value="f.id">{{ f.name }}</option></select></label>
    </div>
    <Feedback :busy="busy" :error="error" />
    <section v-if="isPayment && rental" class="panel stripes stack"><h2>Начисления</h2>
      <p v-if="!charges.length && !busy" class="subtle">Начислений пока нет.</p>
      <ul class="rows">
        <li v-for="charge in charges" :key="charge.id" class="row">
          <div><strong>{{ money(charge.amount) }}</strong><p class="subtle">К оплате {{ date(charge.dueDate) }}</p></div>
          <span class="badge" :data-state="charge.status">{{ label(charge.status) }}</span>
          <div v-if="rental.status === 'Active' && writable && charge.status !== 'Paid'" class="actions">
            <button v-if="!session.landlord && charge.status === 'Pending'" class="button primary" :disabled="busy" @click="act(charge,'mark-paid')">Отметить перевод</button>
            <button v-if="session.landlord" class="button primary" :disabled="busy" @click="act(charge,'confirm')">Подтвердить оплату</button>
            <button v-if="session.landlord && charge.status === 'AwaitingConfirmation'" class="button" :disabled="busy" @click="act(charge,'reject')">Отклонить</button>
          </div>
        </li>
      </ul>
    </section>
    <section v-else-if="!isPayment && (rental || facilityId)" class="panel stripes stripes-blue stack">
      <h2>{{ facilityId ? 'Личные документы' : 'Общие документы' }}</h2>
      <FilesPanel :key="facilityId || rentalId" :endpoint="facilityId ? '/facilities/' + facilityId + '/documents' : '/rentals/' + rentalId + '/documents'"
        :writable="writable && (facilityId ? facilities.find(f => f.id === facilityId)?.status !== 'Archived' : rental?.status === 'Active')" :removable="!!facilityId" />
    </section>
    <p v-else-if="!busy && !error" class="panel empty">Выберите объект или период аренды.</p>
  </div>
</template>

