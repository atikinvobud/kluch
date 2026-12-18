<script setup lang="ts">
import { KeyRound } from 'lucide-vue-next'
import { onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import Feedback from '../components/Feedback.vue'
import TermsFields from '../components/TermsFields.vue'
import { api } from '../http'
import { date, label, localDay, money } from '../format'
import { useSession } from '../session'
import { useTask } from '../task'
import type { Facility, Rental, RentalTerms } from '../types'

const route = useRoute()
const router = useRouter()
const session = useSession()
const today = localDay()
const selection = ref(false)
const facilityId = ref(typeof route.query.facility === 'string' ? route.query.facility : '')
const status = ref('')
const page = ref(1)
const rows = ref<Rental[]>([])
const facilities = ref<Facility[]>([])
const terms = ref<RentalTerms>({ startDate: today, endDate: '', monthlyPrice: 0, paymentDay: 1 })
const { busy, error, run } = useTask()
const statuses = ['Draft','Invited','Scheduled','Active','Completed','Cancelled']

async function load() {
  rows.value = (await api.get<Rental[]>('/rentals', {
    params: { status: status.value || undefined, page: page.value, pageSize: 30, facilityId: facilityId.value || undefined },
  })).data
}
onMounted(() => {
  void run(async () => {
    if (session.landlord) {
      facilities.value = (await api.get<Facility[]>('/facilities', { params: { pageSize: 100 } })).data
      if (route.query.create === 'yes' && facilityId.value) {
        selection.value = true
        chooseDefault()
      }
    }
    await load()
  })
})

function chooseDefault() {
  terms.value.monthlyPrice = facilities.value.find(f => f.id === facilityId.value)?.price ?? 0
}

async function save() {
  await run(async () => {
    const { data } = await api.post<Rental>('/facilities/' + facilityId.value + '/rentals', terms.value)
    await router.push('/rentals/' + data.id)
  })
}

async function changePage(next: number) {
  page.value = next
  await run(load)
}
</script>

<template>
  <header class="page-intro"><div><h1>Аренда</h1><p class="subtle">Текущие договорённости и история по каждому объекту.</p></div>
    <button v-if="session.landlord && facilities.some(f => f.status !== 'Archived')" class="button primary" @click="selection = !selection"><KeyRound :size="18" />{{ selection ? 'Свернуть форму' : 'Создать аренду' }}</button>
  </header>
  <div class="stack">
    <Feedback :busy="busy" :error="error" />
    <form v-if="selection" class="panel stack" @submit.prevent="save">
      <h2>Новая аренда</h2>
      <label>Объект<select v-model="facilityId" required @change="chooseDefault"><option value="">Выберите объект</option>
        <option v-for="f in facilities.filter(f => f.status !== 'Archived')" :key="f.id" :value="f.id">{{ f.name }}</option>
      </select></label>
      <TermsFields v-model="terms" />
      <div><button class="button primary" :disabled="busy">Сохранить черновик</button></div>
    </form>
    <div class="filter"><label v-if="session.landlord">Объект<select v-model="facilityId" @change="changePage(1)">
      <option value="">Все объекты</option><option v-for="f in facilities" :key="f.id" :value="f.id">{{ f.name }}</option></select></label>
      <label>Статус<select v-model="status" @change="changePage(1)"><option value="">Все периоды</option>
        <option v-for="key in (session.landlord ? statuses : statuses.slice(2))" :key="key" :value="key">{{ label(key) }}</option></select></label>
    </div>
    <div v-if="rows.length" class="grid">
      <RouterLink v-for="r in rows" :key="r.id" class="card-link stack" :to="'/rentals/' + r.id">
        <div class="actions"><h2>{{ r.facilityName }}</h2><span class="badge" :data-state="r.status">{{ label(r.status) }}</span></div>
        <p class="subtle">{{ date(r.startDate) }} — {{ date(r.endDate) }}</p><strong>{{ money(r.monthlyPrice) }} / мес.</strong>
      </RouterLink>
    </div>
    <p v-else-if="!busy && !error" class="panel empty">Периодов аренды пока нет.</p>
    <div v-if="page > 1 || rows.length === 30" class="actions">
      <button class="button" :disabled="busy || page === 1" @click="changePage(page - 1)">Назад</button>
      <button class="button" :disabled="busy || rows.length < 30" @click="changePage(page + 1)">Дальше</button>
    </div>
  </div>
</template>
