<script setup lang="ts">
import { onUnmounted, ref, watch } from 'vue'
import { api } from '../http'

const props = defineProps<{ path: string; alt: string }>()
const source = ref('')
let generation = 0

function release() {
  if (source.value) URL.revokeObjectURL(source.value)
  source.value = ''
}

watch(() => props.path, async path => {
  const request = ++generation
  release()
  try {
    const { data } = await api.get<Blob>(path, { responseType: 'blob' })
    if (request === generation && data.type.startsWith('image/')) source.value = URL.createObjectURL(data)
  } catch { /* The adjacent download action reports access and transfer errors. */ }
}, { immediate: true })

onUnmounted(() => { generation++; release() })
</script>

<template><img v-if="source" :src="source" :alt="alt" class="rounded-xl object-cover" loading="lazy" decoding="async" /></template>
