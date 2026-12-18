<script setup lang="ts">
import { onMounted, ref } from 'vue'
import Feedback from '../components/Feedback.vue'
import { api } from '../http'
import { date, label } from '../format'
import type { Rental } from '../types'
import { useTask } from '../task'

const rows = ref<{ renterId: string; name?: string; surname?: string; rental: Rental }[]>([])
const { busy, error, run } = useTask()
onMounted(() => { void run(async () => { rows.value = (await api.get<typeof rows.value>('/rentals/participants')).data }) })
</script>

<template>
  <header class="page-intro"><div><h1>Жильцы</h1><p class="subtle">Участники текущих и завершённых аренд.</p></div></header>
  <section class="panel stack">
    <Feedback :busy="busy" :error="error" />
    <ul class="rows">
      <li v-for="row in rows" :key="row.rental.id" class="row">
        <div><strong>{{ [row.name, row.surname].filter(Boolean).join(' ') || 'Архивный аккаунт' }}</strong><p class="subtle">{{ row.rental.facilityName }} · {{ date(row.rental.startDate) }}</p></div>
        <span class="badge" :data-state="row.rental.status">{{ label(row.rental.status) }}</span>
        <RouterLink class="button" :to="'/rentals/' + row.rental.id">Период аренды</RouterLink>
      </li>
    </ul>
    <p v-if="!rows.length && !busy && !error" class="empty">Вы ещё не подключили жильцов.</p>
  </section>
</template>
