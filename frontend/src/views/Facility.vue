<script setup lang="ts">
import { Building2, KeyRound, ArrowLeft } from 'lucide-vue-next'
import { computed, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import Feedback from '../components/Feedback.vue'
import FilesPanel from '../components/FilesPanel.vue'
import { api } from '../http'
import { address, label, money } from '../format'
import { useSession } from '../session'
import { useTask } from '../task'
import type { Facility, Rental } from '../types'

const session = useSession()
const route = useRoute()
const router = useRouter()
const record = ref<Facility>()
const rentals = ref<Rental[]>([])
const types = ref<{ id: number; name: string }[]>([])
const editable = ref(false)
const editing = ref(false)
const tab = ref('overview')
const { busy, error, notice, run } = useTask()
const id = computed(() => typeof route.params.id === 'string' ? route.params.id : '')
const form = reactive({
  name: '', typeId: 1, price: 0, description: '', contactPhone: '', version: 1,
  address: { town: '', street: '', houseNumber: '', building: '', apartment: '', floor: '', entrance: '' },
})
const fields = [
  ['town', 'Город'], ['street', 'Улица'], ['houseNumber', 'Дом'], ['building', 'Корпус'],
  ['apartment', 'Квартира'], ['floor', 'Этаж'], ['entrance', 'Подъезд'],
] as const

async function load() {
  types.value = (await api.get<typeof types.value>('/facilities/types')).data
  if (!id.value) { record.value = undefined; rentals.value = []; return }
  const { data } = await api.get<Facility>('/facilities/' + id.value)
  record.value = data
  form.name = data.name
  form.typeId = data.typeId
  form.price = data.price
  form.description = data.description ?? ''
  form.contactPhone = data.contactPhone ?? ''
  form.version = data.version
  for (const [key] of fields) form.address[key] = data.address[key] ?? ''
  rentals.value = (await api.get<Rental[]>('/rentals', { params: { facilityId: id.value, pageSize: 100 } })).data
  if (session.landlord) {
    editable.value = (await api.get<{ writable: boolean }>('/subscriptions/facilities/' + id.value + '/entitlement')).data.writable
  }
}
watch(id, () => {
  tab.value = 'overview'
  editing.value = false
  void run(load)
}, { immediate: true })

async function save() {
  await run(async () => {
    if (id.value) {
      await api.patch('/facilities/' + id.value, form)
      editing.value = false
      await load()
    } else {
      const { data } = await api.post<Facility>('/facilities', form)
      await router.push('/facilities/' + data.id)
    }
  }, 'Объект сохранён.')
}

async function action(op: 'archive' | 'restore' | 'delete') {
  if (op === 'delete' && !window.confirm('Удалить объект?')) return
  await run(async () => {
    const path = '/facilities/' + id.value
    if (op === 'delete') {
      await api.delete(path)
      await router.replace('/facilities')
    } else {
      await api.post(path + '/' + op)
      await load()
    }
  })
}
const canEdit = computed(() => session.landlord && editable.value && record.value?.status !== 'Archived')
const hasHistory = computed(() => rentals.value.some(r => r.renterId))
</script>

<template>
  <header class="page-intro">
    <div><RouterLink class="back mb-3 mt-0" to="/facilities"><ArrowLeft :size="16" /> Объекты</RouterLink>
      <h1>{{ id ? record?.name ?? 'Объект' : 'Новый объект' }}</h1>
      <p v-if="record" class="subtle">{{ address(record.address) }}</p>
    </div>
    <span v-if="record" class="badge" :data-state="record.status">{{ label(record.status) }}</span>
  </header>
  <div class="stack">
    <Feedback :busy="busy" :error="error" :notice="notice" />
    <form v-if="!id || editing" class="panel stripes stripes-warm stack" @submit.prevent="save">
      <h2>{{ editing ? 'Редактировать объект' : 'Карточка жилья' }}</h2>
      <div class="form-grid">
        <label>Название<input v-model.trim="form.name" maxlength="160" required /></label>
        <label>Тип<select v-model.number="form.typeId" required><option v-for="type in types" :key="type.id" :value="type.id">{{ type.name }}</option></select></label>
        <label>Месячная стоимость, ₽<input v-model.number="form.price" type="number" step=".01" min="0" required /></label>
        <label>Контактный телефон<input v-model.trim="form.contactPhone" type="tel" maxlength="32" /></label>
        <label v-for="[key, text] in fields" :key="key">{{ text }}
          <input v-model.trim="form.address[key]" :required="['town','street','houseNumber'].includes(key)" :maxlength="key === 'town' || key === 'street' ? 120 : 24" />
        </label>
        <label class="full">Описание<textarea v-model.trim="form.description" maxlength="4000" /></label>
      </div>
      <div class="actions"><button class="button primary" :disabled="busy">Сохранить</button><button v-if="editing" class="button" type="button" @click="editing = false">Отмена</button></div>
    </form>
    <template v-else-if="record">
      <p v-if="session.landlord && !editable && record.status !== 'Archived'" class="feedback feedback-error">Объект доступен для чтения. <RouterLink to="/subscriptions">Управление подпиской</RouterLink></p>
      <div class="actions facility-tabs" aria-label="Разделы объекта">
        <button v-for="[key, text] in [['overview','Сводка'],['photos','Фотографии'], ...(session.landlord ? [['documents','Личные документы']] : [])]"
          :key="key" :class="['button', tab === key && 'primary']" :aria-pressed="tab === key" @click="tab = key || 'overview'">{{ text }}</button>
        <RouterLink class="button" :to="{ path: '/requests', query: { facility: id } }">Заявки</RouterLink>
        <RouterLink class="button" :to="{ path: '/payments', query: { rental: rentals[0]?.id } }">Платежи</RouterLink>
        <RouterLink v-if="rentals.some(r => r.status === 'Active' || r.status === 'Completed')" class="button" :to="'/messages/' + rentals.find(r => r.status === 'Active' || r.status === 'Completed')?.id">Чат</RouterLink>
      </div>
      <section v-if="tab === 'overview'" class="panel stripes stripes-warm stack">
        <h2><Building2 class="inline" :size="20" /> О жилье</h2>
        <dl class="grid"><div><dt>Тип</dt><dd>{{ types.find(type => type.id === record?.typeId)?.name }}</dd></div>
          <div><dt>Стоимость по умолчанию</dt><dd>{{ money(record.price) }} / мес.</dd></div>
          <div v-if="record.contactPhone"><dt>Контактный телефон</dt><dd>{{ record.contactPhone }}</dd></div>
          <div class="full" v-if="record.description"><dt>Описание</dt><dd class="with-breaks">{{ record.description }}</dd></div></dl>
        <div v-if="session.landlord" class="actions">
          <button v-if="canEdit" class="button" @click="editing = true">Редактировать</button>
          <button v-if="record.status === 'Archived'" class="button" :disabled="busy || !editable" @click="action('restore')">Восстановить</button>
          <button v-else-if="record.status === 'Free' && !record.awaitingMoveIn" class="button" :disabled="busy" @click="action('archive')">Архивировать</button>
          <button v-if="!hasHistory && !record.awaitingMoveIn" class="button danger" :disabled="busy" @click="action('delete')">Удалить</button>
        </div>
      </section>
      <section v-else-if="tab === 'photos'" class="panel stripes stripes-warm stack"><h2>Фотографии</h2>
        <FilesPanel :key="id + 'photos'" :endpoint="'/facilities/' + id + '/photos'" :writable="canEdit" removable photo /></section>
      <section v-else class="panel stripes stripes-blue stack"><h2>Личные документы</h2>
        <FilesPanel :key="id + 'documents'" :endpoint="'/facilities/' + id + '/documents'" :writable="canEdit" removable /></section>
      <section class="panel stack">
        <div class="actions justify-between"><h2><KeyRound class="inline" :size="18" /> Аренда</h2>
          <RouterLink v-if="canEdit && !record.awaitingMoveIn && record.status !== 'Rented'" class="button primary" :to="{ path: '/rentals', query: { facility: id, create: 'yes' } }">Создать аренду</RouterLink>
        </div>
        <ul v-if="rentals.length" class="rows">
          <li v-for="rental in rentals" :key="rental.id" class="row"><RouterLink :to="'/rentals/' + rental.id">{{ rental.startDate }} — {{ rental.endDate }}</RouterLink><span class="badge" :data-state="rental.status">{{ label(rental.status) }}</span></li>
        </ul>
        <p v-else class="subtle">Периодов аренды пока нет.</p>
      </section>
    </template>
  </div>
</template>
