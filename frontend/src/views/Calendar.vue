<script setup lang="ts">
import { ChevronLeft, ChevronRight } from 'lucide-vue-next'
import { computed, onMounted, ref, watch } from 'vue'
import Feedback from '../components/Feedback.vue'
import { api } from '../http'
import { date, localDay } from '../format'
import { useTask } from '../task'
import type { Facility } from '../types'

interface CalendarEntry { id: string; type: string; title: string; date: string; rentalId: string; facilityId: string }
const today = new Date()
const month = ref(new Date(today.getFullYear(), today.getMonth(), 1))
const selected = ref(localDay(today))
const facility = ref('')
const facilities = ref<Facility[]>([])
const entries = ref<CalendarEntry[]>([])
const { busy, error, run } = useTask()
const title = computed(() => new Intl.DateTimeFormat('ru-RU', { month: 'long', year: 'numeric' }).format(month.value))
const days = computed(() => {
  const offset = (month.value.getDay() + 6) % 7
  return Array.from({ length: 42 }, (_, index) => {
    const day = new Date(month.value.getFullYear(), month.value.getMonth(), index - offset + 1)
    return { day: day.getDate(), iso: localDay(day), other: day.getMonth() !== month.value.getMonth() }
  })
})
const grouped = computed(() => {
  const result = new Map<string, CalendarEntry[]>()
  for (const item of entries.value) {
    const group = result.get(item.date) ?? []
    group.push(item)
    result.set(item.date, group)
  }
  return result
})

async function load() {
  entries.value = (await api.get<CalendarEntry[]>('/calendar', { params: {
    from: days.value[0]?.iso, to: days.value.at(-1)?.iso, facilityId: facility.value || undefined,
  } })).data
}
onMounted(() => { void run(async () => {
  facilities.value = (await api.get<Facility[]>('/facilities', { params: { pageSize: 100 } })).data
  await load()
}) })
watch([month, facility], () => { void run(load) })

function shift(step: number) {
  month.value = new Date(month.value.getFullYear(), month.value.getMonth() + step, 1)
  selected.value = localDay(month.value)
}

function destination(item: CalendarEntry) {
  if (item.type === 'RequestCreated') return '/requests/' + item.id
  if (item.type === 'RentDue') return '/payments?rental=' + item.rentalId
  return '/rentals/' + item.rentalId
}
</script>

<template>
  <header class="page-intro"><div><h1>Календарь</h1><p class="subtle">Даты аренды, начислений и заявок.</p></div></header>
  <section class="panel stack">
    <div class="filter justify-between">
      <div class="actions">
        <button class="icon-button" aria-label="Предыдущий месяц" :disabled="busy" @click="shift(-1)"><ChevronLeft :size="19" /></button>
        <h2 class="capitalize">{{ title }}</h2>
        <button class="icon-button" aria-label="Следующий месяц" :disabled="busy" @click="shift(1)"><ChevronRight :size="19" /></button>
      </div>
      <label>Объект<select v-model="facility" :disabled="busy"><option value="">Все объекты</option>
        <option v-for="item in facilities" :key="item.id" :value="item.id">{{ item.name }}</option></select></label>
    </div>
    <Feedback :busy="busy" :error="error" />
    <div class="calendar-grid" aria-label="Дни месяца">
      <strong v-for="day in ['Пн','Вт','Ср','Чт','Пт','Сб','Вс']" :key="day" class="subtle text-center">{{ day }}</strong>
      <div v-for="day in days" :key="day.iso" :class="['calendar-cell', day.other && 'calendar-off', selected === day.iso && 'calendar-selected']">
        <button type="button" class="w-full text-start" :aria-label="date(day.iso)" :aria-pressed="selected === day.iso" @click="selected = day.iso">{{ day.day }}</button>
        <RouterLink v-for="event in grouped.get(day.iso)?.slice(0, 2)" :key="event.id + event.type" :to="destination(event)">{{ event.title }}</RouterLink>
      </div>
    </div>
    <section class="stack">
      <h2>{{ date(selected) }}</h2>
      <p v-if="!grouped.get(selected)?.length" class="subtle">Событий нет.</p>
      <ul class="rows"><li v-for="event in grouped.get(selected)" :key="event.id + event.type" class="row">
        <RouterLink :to="destination(event)">{{ event.title }}</RouterLink></li></ul>
    </section>
  </section>
</template>
