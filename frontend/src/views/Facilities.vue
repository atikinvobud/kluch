<script setup lang="ts">
import { ArrowRight, Building2, Plus } from 'lucide-vue-next'
import { onMounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import Feedback from '../components/Feedback.vue'
import ImagePreview from '../components/ImagePreview.vue'
import { api } from '../http'
import { address, label, money } from '../format'
import type { Facility } from '../types'
import { useSession } from '../session'
import { useTask } from '../task'

const session = useSession()
const rows = ref<Facility[]>([])
const route = useRoute()
const status = ref(route.query.status === 'Rented' ? 'Rented' : '')
const page = ref(1)
const { busy, error, run } = useTask()
const types = ['', 'Квартира', 'Апартаменты', 'Комната', 'Дом']
async function load() {
  rows.value = (await api.get<Facility[]>('/facilities', { params: { status: status.value || undefined, page: page.value, pageSize: 24 } })).data
}
function filter() { if (page.value === 1) void run(load); else page.value = 1 }
watch(page, () => { void run(load) })
onMounted(() => { void run(load) })
</script>

<template>
  <header class="page-intro"><div><h1>Объекты</h1><p class="subtle">{{ session.landlord ? 'Карточки жилья, которым вы управляете.' : 'Жильё в вашей активной аренде.' }}</p></div>
    <RouterLink v-if="session.landlord" class="button primary" to="/facilities/new"><Plus :size="18" /> Добавить объект</RouterLink>
  </header>
  <div class="stack">
    <div v-if="session.landlord" class="filter"><label>Статус<select v-model="status" @change="filter">
      <option value="">Все объекты</option><option v-for="key in ['Free', 'Rented', 'Archived']" :key="key" :value="key">{{ label(key) }}</option>
    </select></label></div>
    <Feedback :busy="busy" :error="error" />
    <div v-if="rows.length" class="facility-list">
      <RouterLink v-for="row in rows" :key="row.id" class="card-link facility-card" :to="'/facilities/' + row.id">
        <div class="facility-cover">
          <ImagePreview v-if="row.coverPhotoId" :path="'/documents/' + row.coverPhotoId + '/download'" :alt="row.name" />
          <Building2 v-else :size="32" aria-hidden="true" />
        </div>
        <div class="facility-details stack">
        <div class="actions"><Building2 :size="22" aria-hidden="true" /><span class="badge" :data-state="row.status">{{ label(row.status) }}</span><span v-if="row.awaitingMoveIn" class="badge">Ожидает заселения</span><span v-if="row.underRepair" class="badge">В ремонте</span></div>
        <div><h2>{{ row.name }}</h2><p class="subtle">{{ address(row.address) }}</p></div>
        <div><p class="subtle">{{ types[row.typeId] }}</p><strong>{{ money(row.price) }} / мес.</strong></div>
        <p v-if="row.description" class="subtle facility-description">{{ row.description }}</p>
        <ArrowRight class="justify-self-end" :size="20" aria-hidden="true" />
        </div>
      </RouterLink>
    </div>
    <div v-else-if="!busy && !error" class="panel empty"><Building2 class="mx-auto" :size="28" aria-hidden="true" /><p>В этом списке пока нет объектов.</p>
      <RouterLink v-if="!session.landlord" class="button" to="/rentals">История аренды</RouterLink></div>
    <div v-if="page > 1 || rows.length === 24" class="actions">
      <button class="button" :disabled="busy || page === 1" @click="page--">Назад</button><span>Страница {{ page }}</span>
      <button class="button" :disabled="busy || rows.length < 24" @click="page++">Дальше</button>
    </div>
  </div>
</template>
