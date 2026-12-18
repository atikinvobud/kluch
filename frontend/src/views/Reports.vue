<script setup lang="ts">
import { Download } from 'lucide-vue-next'
import { onMounted, reactive, ref } from 'vue'
import Feedback from '../components/Feedback.vue'
import { api, download } from '../http'
import { localDay } from '../format'
import { useTask } from '../task'
import type { Facility } from '../types'

const today = new Date()
const form = reactive({ facilityId: '', format: 'xlsx', from: localDay(new Date(today.getFullYear(), today.getMonth(), 1)), to: localDay(today) })
const facilities = ref<Facility[]>([])
const { busy, error, run } = useTask()
onMounted(() => { void run(async () => { facilities.value = (await api.get<Facility[]>('/facilities', { params: { pageSize: 100 } })).data }) })
function submit() {
  const fields = new URLSearchParams({ format: form.format, from: form.from, to: form.to })
  if (form.facilityId) fields.set('facilityId', form.facilityId)
  void run(() => download('/reports/export?' + fields, 'kluchnik-' + form.from + '-' + form.to + '.' + form.format))
}
</script>

<template>
  <header class="page-intro"><div><h1>Отчёты</h1><p class="subtle">Выгрузка объектов, периодов аренды, платежей и заявок.</p></div></header>
  <form class="panel stack" @submit.prevent="submit">
    <h2>Параметры отчёта</h2>
    <div class="form-grid">
      <label>Объект<select v-model="form.facilityId"><option value="">Все объекты</option>
        <option v-for="f in facilities" :key="f.id" :value="f.id">{{ f.name }}</option></select></label>
      <label>Формат<select v-model="form.format"><option value="xlsx">Excel (.xlsx)</option><option value="pdf">PDF (.pdf)</option></select></label>
      <label>С даты<input v-model="form.from" type="date" required /></label><label>По дату<input v-model="form.to" type="date" :min="form.from" required /></label>
    </div>
    <Feedback :error="error" />
    <div><button class="button primary" :disabled="busy"><Download :size="17" /> Скачать отчёт</button></div>
  </form>
</template>
