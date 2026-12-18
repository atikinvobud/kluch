<script setup lang="ts">
import type { RentalTerms } from '../types'
const terms = defineModel<RentalTerms>({ required: true })
defineProps<{ lockStart?: boolean; lockEnd?: boolean }>()
</script>

<template>
  <div class="form-grid">
    <label>Начало аренды<input v-model="terms.startDate" type="date" required :disabled="lockStart" /></label>
    <label>Окончание аренды<input v-model="terms.endDate" type="date" :min="terms.startDate" required :disabled="lockEnd" /></label>
    <label>Плата за месяц, ₽<input v-model.number="terms.monthlyPrice" type="number" step=".01" min="0" required /></label>
    <label>День оплаты<input v-model.number="terms.paymentDay" type="number" min="1" max="31" required /></label>
    <label>Залог, ₽<input :value="terms.depositAmount ?? ''" type="number" step=".01" min="0"
      @input="terms.depositAmount = ($event.target as HTMLInputElement).value === '' ? null : Number(($event.target as HTMLInputElement).value)" /></label>
    <label>Условия возврата залога<input v-model.trim="terms.depositReturnTerms" maxlength="4000" /></label>
    <label>Коммунальные условия<textarea v-model.trim="terms.utilitiesTerms" maxlength="4000" /></label>
    <label>Дополнительные условия<textarea v-model.trim="terms.additionalTerms" maxlength="4000" /></label>
  </div>
  <p class="subtle">Сумма начисляется за каждый месяц аренды полностью, включая неполные месяцы.</p>
</template>
