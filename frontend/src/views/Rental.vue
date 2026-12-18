<script setup lang="ts">
import { ArrowLeft, Copy, FileText, MessageCircle } from 'lucide-vue-next'
import { computed, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import Feedback from '../components/Feedback.vue'
import TermsSummary from '../components/TermsSummary.vue'
import TermsFields from '../components/TermsFields.vue'
import FilesPanel from '../components/FilesPanel.vue'
import { api } from '../http'
import { address, date, label } from '../format'
import type { Proposal, Rental, RentalTerms } from '../types'
import { useSession } from '../session'
import { useTask } from '../task'

const session = useSession()
const route = useRoute()
const id = computed(() => String(route.params.id))
const rental = ref<Rental>()
const proposals = ref<Proposal[]>([])
const writable = ref(false)
const invitation = ref<{ url: string; expiresAt: string }>()
const change = ref<'TermsChange' | 'Extend' | 'Draft'>()
const terms = ref<RentalTerms>({ startDate: '', endDate: '', monthlyPrice: 0, paymentDay: 1 })
const { busy, error, notice, run } = useTask()
const path = computed(() => '/rentals/' + id.value)

async function load() {
  const { data } = await api.get<Rental>(path.value)
  rental.value = data
  proposals.value = (await api.get<Proposal[]>(path.value + '/proposals')).data
  writable.value = session.landlord
    ? (await api.get<{ writable: boolean }>('/subscriptions/facilities/' + data.facilityId + '/entitlement')).data.writable
    : data.status === 'Active' && data.writable !== false
}
watch(id, () => { invitation.value = undefined; change.value = undefined; void run(load) }, { immediate: true })

async function act(op: 'invitations' | 'revoke' | 'complete' | 'cancel' | 'terminate') {
  if ((op === 'complete' || op === 'cancel') && !window.confirm(op === 'complete' ? 'Завершить аренду?' : 'Отменить аренду?')) return
  await run(async () => {
    if (op === 'invitations') {
      invitation.value = (await api.post<typeof invitation.value>(path.value + '/invitations')).data
    } else {
      invitation.value = undefined
      if (op === 'revoke') await api.delete(path.value + '/invitations/current')
      else if (op === 'terminate') await api.post(path.value + '/proposals', { type: 'TerminateRequest', version: rental.value?.version })
      else await api.post(path.value + '/' + op)
    }
    await load()
  })
}

function edit(kind: typeof change.value) {
  const r = rental.value
  if (!r) return
  terms.value = {
    startDate: r.startDate, endDate: r.endDate, monthlyPrice: r.monthlyPrice, paymentDay: r.paymentDay,
    depositAmount: r.depositAmount, depositReturnTerms: r.depositReturnTerms, utilitiesTerms: r.utilitiesTerms, additionalTerms: r.additionalTerms,
  }
  change.value = kind
}

async function submitTerms() {
  await run(async () => {
    if (change.value === 'Draft') await api.patch(path.value + '/draft', { ...terms.value, version: rental.value?.version })
    else await api.post(path.value + '/proposals', { type: change.value, terms: terms.value, version: rental.value?.version })
    change.value = undefined
    await load()
  }, 'Изменения сохранены.')
}

function resolve(proposal: Proposal, decision: 'accept' | 'reject') {
  void run(async () => {
    await api.post(path.value + '/proposals/' + proposal.id + '/' + decision)
    await load()
  })
}
const inviteUrl = computed(() => invitation.value ? new URL(invitation.value.url, location.origin).href : '')
function copyInvite() { return navigator.clipboard.writeText(inviteUrl.value) }
const active = computed(() => rental.value?.status === 'Active')
</script>

<template>
  <header class="page-intro"><div><RouterLink class="back mb-3 mt-0" to="/rentals"><ArrowLeft :size="16" /> Аренда</RouterLink>
    <h1>{{ rental?.facilityName ?? 'Период аренды' }}</h1></div>
    <span v-if="rental" class="badge" :data-state="rental.status">{{ label(rental.status) }}</span>
  </header>
  <div class="stack">
    <Feedback :busy="busy" :error="error" :notice="notice" />
    <template v-if="rental">
      <p v-if="rental.snapshot" class="feedback feedback-ok">Архив за период {{ date(rental.startDate) }} — {{ date(rental.endDate) }}. {{ address(rental.snapshot.address) }}</p>
      <p v-else-if="(session.landlord || active) && !writable" class="feedback feedback-error">Изменения недоступны на текущем тарифе.
        <RouterLink v-if="session.landlord" to="/subscriptions">Управление подпиской</RouterLink></p>
      <section class="panel stack">
        <h2>Условия аренды</h2><TermsSummary :terms="rental" />
        <p class="subtle">Сумма начисляется за каждый месяц аренды полностью, включая неполные месяцы.</p>
        <div class="actions">
          <button v-if="session.landlord && rental.status === 'Draft' && writable" class="button" :disabled="busy" @click="edit('Draft')">Изменить черновик</button>
          <button v-if="session.landlord && ['Draft', 'Invited'].includes(rental.status) && writable" class="button primary"
            :disabled="busy" @click="act('invitations')">{{ rental.status === 'Invited' ? 'Перевыпустить ссылку' : 'Создать приглашение' }}</button>
          <button v-if="session.landlord && rental.status === 'Invited' && writable" class="button" :disabled="busy" @click="act('revoke')">Отозвать ссылку</button>
          <button v-if="session.landlord && ['Draft', 'Invited', 'Scheduled'].includes(rental.status)" class="button danger" :disabled="busy" @click="act('cancel')">Отменить аренду</button>
          <button v-if="session.landlord && active && writable" class="button" :disabled="busy" @click="edit('TermsChange')">Предложить условия</button>
          <button v-if="session.landlord && active && writable" class="button" :disabled="busy" @click="edit('Extend')">Предложить продление</button>
          <button v-if="session.landlord && active" class="button danger" :disabled="busy" @click="act('complete')">Завершить аренду</button>
          <button v-if="!session.landlord && active && !proposals.some(p => p.type === 'TerminateRequest' && p.status === 'Pending' && p.baseVersion === rental?.version)"
            class="button" :disabled="busy" @click="act('terminate')">Запросить завершение</button>
        </div>
        <div v-if="invitation" class="stack line-item">
          <label>Одноразовая ссылка<input :value="inviteUrl" readonly /></label>
          <p class="subtle">Действует до {{ date(invitation.expiresAt) }}. Сохраните ссылку для передачи жильцу.</p>
          <div><button class="button" type="button" @click="run(copyInvite, 'Ссылка скопирована.')"><Copy :size="16" /> Скопировать</button></div>
        </div>
      </section>
      <form v-if="change" class="panel stack" @submit.prevent="submitTerms">
        <h2>{{ change === 'Draft' ? 'Изменить черновик' : label(change) }}</h2>
        <TermsFields v-model="terms" :lock-start="change !== 'Draft'" :lock-end="change === 'TermsChange'" />
        <div class="actions"><button class="button primary" :disabled="busy">Сохранить</button><button type="button" class="button" @click="change = undefined">Отмена</button></div>
      </form>
      <section v-if="proposals.length || active" class="panel stack">
        <h2>Предложения</h2>
        <p v-if="!proposals.length" class="subtle">Открытых предложений пока нет.</p>
        <div v-for="proposal in proposals" :key="proposal.id" class="line-item stack">
          <div class="row"><strong>{{ label(proposal.type) }}</strong><span class="badge">{{ proposal.status === 'Pending' ? (proposal.baseVersion === rental.version ? 'Ожидает решения' : 'Устарело') : label(proposal.status) }}</span></div>
          <TermsSummary v-if="proposal.terms" :terms="proposal.terms" />
          <div v-if="active && proposal.status === 'Pending' && proposal.baseVersion === rental.version &&
            (proposal.type === 'TerminateRequest' ? session.landlord : !session.landlord && writable)" class="actions">
            <button class="button primary" :disabled="busy" @click="resolve(proposal, 'accept')">Принять</button>
            <button class="button" :disabled="busy" @click="resolve(proposal, 'reject')">Отклонить</button>
          </div>
        </div>
      </section>
      <div v-if="rental.renterId && ['Active', 'Completed'].includes(rental.status)" class="actions">
        <RouterLink class="button" :to="'/messages/' + id"><MessageCircle :size="17" /> Чат</RouterLink>
        <RouterLink class="button" :to="{ path: '/payments', query: { rental: id } }">Начисления</RouterLink>
        <RouterLink class="button" :to="{ path: '/requests', query: { rental: id } }">Заявки по аренде</RouterLink>
      </div>
      <section v-if="rental.renterId" class="panel stack">
        <h2><FileText class="inline" :size="18" /> Общие документы</h2>
        <FilesPanel :key="id" :endpoint="path + '/documents'" :writable="active && writable" />
      </section>
    </template>
  </div>
</template>

