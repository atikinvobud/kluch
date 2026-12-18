<script setup lang="ts">
import { date, money } from '../format'
import type { RentalTerms } from '../types'
defineProps<{ terms: RentalTerms }>()
</script>

<template>
  <dl class="grid">
    <div><dt>Начало</dt><dd>{{ date(terms.startDate) }}</dd></div>
    <div><dt>Окончание</dt><dd>{{ date(terms.endDate) }}</dd></div>
    <div><dt>Аренда в месяц</dt><dd>{{ money(terms.monthlyPrice) }}</dd></div>
    <div><dt>День оплаты</dt><dd>{{ terms.paymentDay }}-е число</dd></div>
    <div v-if="terms.depositAmount != null"><dt>Залог</dt><dd>{{ money(terms.depositAmount) }}</dd></div>
    <div v-if="terms.depositReturnTerms"><dt>Возврат залога</dt><dd class="with-breaks">{{ terms.depositReturnTerms }}</dd></div>
    <div v-if="terms.utilitiesTerms"><dt>Коммунальные условия</dt><dd class="with-breaks">{{ terms.utilitiesTerms }}</dd></div>
    <div v-if="terms.additionalTerms"><dt>Дополнительные условия</dt><dd class="with-breaks">{{ terms.additionalTerms }}</dd></div>
  </dl>
</template>
