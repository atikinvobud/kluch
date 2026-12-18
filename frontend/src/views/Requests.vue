<script setup lang="ts">
import { ArrowLeft, ClipboardCheck, Download, Plus } from 'lucide-vue-next'
import { computed, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import ImagePreview from '../components/ImagePreview.vue'
import Feedback from '../components/Feedback.vue'
import { api, download, upload } from '../http'
import { date, label } from '../format'
import { useSession } from '../session'
import { useTask } from '../task'
import type { Attachment, Rental, RepairRequest } from '../types'

type History = { id: string; toStatusId: number; reason?: string; changedAt: string }
type Comment = { id: string; authorId: string; text: string; createdAt: string }

const session = useSession()
const route = useRoute()
const router = useRouter()
const id = computed(() => typeof route.params.id === 'string' ? route.params.id : '')
const rentalFilter = ref(typeof route.query.rental === 'string' ? route.query.rental : '')
const statusFilter = ref('')
const rentals = ref<Rental[]>([])
const requests = ref<RepairRequest[]>([])
const categories = ref<{ id: number; name: string }[]>([])
const details = ref<{ request: RepairRequest; history: History[]; photos: Attachment[] }>()
const comments = ref<Comment[]>([])
const current = computed(() => details.value?.request)
const showForm = ref(false)
const writable = ref(false)
const text = ref('')
const reason = ref('')
const priority = ref('Normal')
const photo = ref<File>()
const photoInput = ref<HTMLInputElement>()
const newRequest = reactive({ rentalId: rentalFilter.value, name: '', description: '', categoryId: 1, priority: 'Normal' })
const { busy, error, notice, run } = useTask()
const statuses = ['New','Accepted','InProgress','Resolved','Closed','Rejected','Cancelled']
const priorities = ['Low','Normal','High','Emergency']
const transitionLabels: Record<string, string> = {
  Accepted: 'Принять', InProgress: 'В работу', Resolved: 'Отметить выполненной',
  Closed: 'Подтвердить выполнение', Rejected: 'Отклонить', Cancelled: 'Отменить заявку',
}

async function loadList() {
  requests.value = (await api.get<RepairRequest[]>('/requests', { params: {
    rentalId: rentalFilter.value || undefined, status: statusFilter.value || undefined, facilityId: route.query.facility, pageSize: 100,
  } })).data
}

async function load() {
  const cat = await api.get<typeof categories.value>('/requests/categories')
  categories.value = cat.data
  if (id.value) {
    details.value = (await api.get<typeof details.value>('/requests/' + id.value)).data
    priority.value = current.value?.priority ?? 'Normal'
    comments.value = (await api.get<Comment[]>('/requests/' + id.value + '/comments')).data
    const { data } = await api.get<Rental>('/rentals/' + current.value?.rentalId)
    writable.value = data.status === 'Active' && data.writable !== false
    if (writable.value && session.landlord)
      writable.value = (await api.get<{ writable: boolean }>('/subscriptions/facilities/' + data.facilityId + '/entitlement')).data.writable
  } else {
    details.value = undefined
    rentals.value = (await api.get<Rental[]>('/rentals', { params: { pageSize: 100, facilityId: route.query.facility } })).data
    await loadList()
  }
}
watch(() => route.fullPath, () => {
  rentalFilter.value = typeof route.query.rental === 'string' ? route.query.rental : ''
  void run(load)
}, { immediate: true })

const actions = computed(() => {
  const r = current.value
  if (!r || !writable.value) return []
  const result: string[] = []
  if (session.landlord) {
    if (r.status === 'New') result.push('Accepted', 'Rejected')
    if (r.status === 'Accepted') result.push('InProgress', 'Rejected')
    if (r.status === 'InProgress') result.push('Resolved')
  } else if (r.status === 'Resolved') result.push('Closed', 'InProgress')
  if (r.createdBy === session.profile?.id && ['New','Accepted'].includes(r.status)) result.push('Cancelled')
  return result
})
const active = computed(() => rentals.value.filter(r => r.status === 'Active' && r.writable !== false))

function create() {
  void run(async () => {
    const { data } = await api.post<RepairRequest>('/rentals/' + newRequest.rentalId + '/requests', newRequest)
    showForm.value = false
    await router.push('/requests/' + data.id)
  })
}

function transition(status: string) {
  if (status === 'Rejected' && !reason.value.trim()) { error.value = 'Укажите причину отклонения.'; return }
  void run(async () => {
    await api.post('/requests/' + id.value + '/transition', { status, reason: reason.value || null, version: current.value?.version })
    reason.value = ''
    await load()
  })
}

function setPriority() {
  void run(async () => {
    await api.patch('/requests/' + id.value + '/priority', { priority: priority.value, version: current.value?.version })
    await load()
  }, 'Приоритет сохранён.')
}

function comment() {
  void run(async () => {
    await api.post('/requests/' + id.value + '/comments', { text: text.value })
    text.value = ''
    await load()
  })
}

function attach() {
  const selected = photo.value
  if (!selected) return
  void run(async () => {
    await upload('/requests/' + id.value + '/photos', selected)
    photo.value = undefined
    if (photoInput.value) photoInput.value.value = ''
    await load()
  }, 'Фотография загружена.')
}
</script>

<template>
  <header class="page-intro"><div>
    <RouterLink v-if="id" class="back mb-3 mt-0" to="/requests"><ArrowLeft :size="16" /> Заявки</RouterLink>
    <h1>{{ id ? current?.name ?? 'Заявка' : 'Заявки' }}</h1><p v-if="!id" class="subtle">Обслуживание жилья и история работ.</p></div>
    <button v-if="!id && active.length" class="button primary" @click="showForm = !showForm"><Plus :size="18" /> Новая заявка</button>
    <span v-if="current" class="badge">{{ label(current.status) }}</span>
  </header>
  <div class="stack">
    <Feedback :busy="busy" :error="error" :notice="notice" />
    <template v-if="!id">
      <form v-if="showForm" class="panel stack" @submit.prevent="create">
        <h2>Создать заявку</h2>
        <div class="form-grid">
          <label>Период аренды<select v-model="newRequest.rentalId" required><option value="">Выберите аренду</option>
            <option v-for="r in active" :key="r.id" :value="r.id">{{ r.facilityName }}</option></select></label>
          <label>Название<input v-model.trim="newRequest.name" maxlength="160" required /></label>
          <label>Категория<select v-model.number="newRequest.categoryId"><option v-for="c in categories" :key="c.id" :value="c.id">{{ c.name }}</option></select></label>
          <label>Приоритет<select v-model="newRequest.priority"><option v-for="p in priorities" :key="p" :value="p">{{ label(p) }}</option></select></label>
          <label class="full">Описание<textarea v-model.trim="newRequest.description" maxlength="4000" required /></label>
        </div>
        <div><button class="button primary" :disabled="busy">Создать</button></div>
      </form>
      <div class="filter"><label>Период<select v-model="rentalFilter" @change="run(loadList)"><option value="">Все периоды</option>
        <option v-for="r in rentals" :key="r.id" :value="r.id">{{ r.facilityName }} · {{ date(r.startDate) }}</option></select></label>
        <label>Статус<select v-model="statusFilter" @change="run(loadList)"><option value="">Все статусы</option>
          <option v-for="s in statuses" :key="s" :value="s">{{ label(s) }}</option></select></label></div>
      <section v-if="requests.length" class="panel">
        <ul class="rows"><li v-for="r in requests" :key="r.id" class="row"><div><RouterLink :to="'/requests/' + r.id"><strong>{{ r.name }}</strong></RouterLink>
          <p class="subtle">{{ categories.find(c => c.id === r.categoryId)?.name }} · {{ label(r.priority) }} · {{ date(r.createdAt) }}</p></div>
          <span class="badge">{{ label(r.status) }}</span></li></ul>
      </section>
      <div v-else-if="!busy && !error" class="panel empty"><ClipboardCheck class="mx-auto" :size="26" /><p>Заявок пока нет.</p></div>
    </template>
    <template v-else-if="current">
      <section class="panel stack">
        <p class="with-breaks">{{ current.description }}</p>
        <dl class="grid"><div><dt>Категория</dt><dd>{{ categories.find(c => c.id === current?.categoryId)?.name }}</dd></div>
          <div><dt>Приоритет</dt><dd>{{ label(current.priority) }}</dd></div></dl>
        <p v-if="current.rejectionReason" class="subtle">Причина отклонения: {{ current.rejectionReason }}</p>
        <form v-if="writable && session.landlord && !['Closed','Rejected','Cancelled'].includes(current.status)" class="filter" @submit.prevent="setPriority">
          <label>Новый приоритет<select v-model="priority"><option v-for="p in priorities" :key="p" :value="p">{{ label(p) }}</option></select></label>
          <button class="button" :disabled="busy || priority === current.priority">Сохранить приоритет</button>
        </form>
        <label v-if="actions.includes('Rejected') || (actions.includes('InProgress') && !session.landlord)">Причина или комментарий
          <input v-model.trim="reason" maxlength="1000" /></label>
        <div v-if="actions.length" class="actions">
          <button v-for="action in actions" :key="action" :class="['button', action === 'Rejected' || action === 'Cancelled' ? 'danger' : 'primary']"
            :disabled="busy" @click="transition(action)">{{ action === 'InProgress' && !session.landlord ? 'Вернуть в работу' : transitionLabels[action] }}</button>
        </div>
      </section>
      <section class="panel stack"><h2>Фотографии</h2>
        <p v-if="!details?.photos.length" class="subtle">Фотографии не прикреплены.</p>
        <div class="grid">
          <figure v-for="file in details?.photos" :key="file.id">
            <ImagePreview :path="'/documents/' + file.id + '/download'" :alt="file.originalFileName" class="mb-2 max-h-52 max-w-full" />
            <button class="button" :disabled="busy"
            @click="run(() => download('/documents/' + file.id + '/download', file.originalFileName))"><Download :size="16" />{{ file.originalFileName }}</button></figure>
        </div>
        <form v-if="writable" class="filter" @submit.prevent="attach"><label>Добавить фотографию
          <input ref="photoInput" type="file" accept=".jpg,.jpeg,.png" @change="photo = ($event.target as HTMLInputElement).files?.[0]" /></label>
          <button class="button" :disabled="busy || !photo">Загрузить</button>
        </form>
      </section>
      <section class="panel stack"><h2>Комментарии</h2>
        <p v-if="!comments.length" class="subtle">Комментариев пока нет.</p>
        <ul class="rows"><li v-for="item in comments" :key="item.id" class="row">
          <div><p class="with-breaks">{{ item.text }}</p><p class="subtle">{{ item.authorId === session.profile?.id ? 'Вы' : 'Собеседник' }} · {{ date(item.createdAt) }}</p></div></li></ul>
        <form v-if="writable" class="stack" @submit.prevent="comment"><label>Комментарий<textarea v-model.trim="text" maxlength="4000" required /></label>
          <div><button class="button primary" :disabled="busy">Отправить</button></div></form>
      </section>
      <section class="panel stack"><h2>История</h2><ul class="rows">
        <li v-for="entry in details?.history" :key="entry.id" class="row"><span>{{ label(statuses[entry.toStatusId - 1]) }}{{ entry.reason ? ' · ' + entry.reason : '' }}</span><time class="subtle" :datetime="entry.changedAt">{{ date(entry.changedAt) }}</time></li>
      </ul></section>
    </template>
  </div>
</template>


