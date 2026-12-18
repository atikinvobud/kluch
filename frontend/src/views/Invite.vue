<script setup lang="ts">
import { KeyRound } from 'lucide-vue-next'
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import Feedback from '../components/Feedback.vue'
import TermsSummary from '../components/TermsSummary.vue'
import { api } from '../http'
import type { Address, Rental, RentalTerms } from '../types'
import { useSession } from '../session'
import { useTask } from '../task'
import { address, date } from '../format'

const route = useRoute()
const router = useRouter()
const session = useSession()
const token = computed(() => String(route.params.token))
const offer = ref<(RentalTerms & { name: string; address: Address; expiresAt: string })>()
const { busy, error, run } = useTask()
watch(token, () => {
  offer.value = undefined
  if (!session.landlord) void run(async () => {
    offer.value = (await api.post<typeof offer.value>('/rentals/invitations/preview', { token: token.value })).data
  })
}, { immediate: true })

function decide(action: 'accept' | 'decline') {
  void run(async () => {
    const { data } = await api.post<Rental>('/rentals/invitations/' + action, { token: token.value })
    await router.replace(action === 'accept' ? '/rentals/' + data.id : '/rentals')
  })
}
</script>

<template>
  <header class="page-intro"><div><h1>Приглашение в аренду</h1></div></header>
  <section class="panel stack">
    <Feedback :busy="busy" :error="error" />
    <p v-if="session.landlord" class="subtle">Для принятия приглашения войдите под аккаунтом арендатора.</p>
    <template v-else-if="offer">
      <h2><KeyRound class="inline" :size="20" /> {{ offer.name }}</h2>
      <p class="subtle">{{ address(offer.address) }}</p>
      <TermsSummary :terms="offer" />
      <p class="subtle">Ссылка действительна до {{ date(offer.expiresAt) }}. Принятие фиксирует условия аренды в Ключнике.</p>
      <div class="actions">
        <button class="button primary" :disabled="busy" @click="decide('accept')">Принять приглашение</button>
        <button class="button" :disabled="busy" @click="decide('decline')">Отклонить</button>
      </div>
    </template>
  </section>
</template>
