<script setup lang="ts">
import { watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import Shell from './components/Shell.vue'
import { useSession } from './session'

const session = useSession()
const route = useRoute()
const router = useRouter()
watch(() => session.profile, profile => {
  if (!profile && !route.meta.guest) {
    void router.replace({ path: '/login', query: route.path.startsWith('/invite/') ? { next: route.path } : {} })
  }
})
</script>

<template>
  <RouterView v-if="route.meta.guest" :key="route.path" />
  <Shell v-else-if="session.profile">
    <RouterView v-slot="{ Component }">
      <component :is="Component" :key="route.path" />
    </RouterView>
  </Shell>
</template>

