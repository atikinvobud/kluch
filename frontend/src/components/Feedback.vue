<script setup lang="ts">
defineProps<{ error?: string; notice?: string; busy?: boolean }>()
</script>

<template>
  <p v-if="error" class="feedback feedback-error" role="alert">{{ error }}</p>
  <p v-if="notice" class="feedback feedback-ok" role="status">{{ notice }}</p>
  <p v-if="busy" class="subtle" role="status">Загрузка…</p>
</template>
