import { defineStore } from 'pinia'
import { computed, ref } from 'vue'
import { api, configureSession, refresh } from './http'
import type { Profile, Session } from './types'

export const useSession = defineStore('session', () => {
  const token = ref('')
  const profile = ref<Profile | null>(null)
  const landlord = computed(() => profile.value?.role === 'Landlord')

  function accept(session: Session | null) {
    token.value = session?.accessToken ?? ''
    profile.value = session?.user ?? null
  }

  configureSession(() => token.value, accept)

  let initialized: Promise<boolean> | undefined
  function restore() {
    initialized ??= refresh()
    return initialized
  }

  async function signIn(action: 'login' | 'register', input: object) {
    const { data } = await api.post<Session>('/users/auth/' + action, input)
    accept(data)
  }

  async function signOut() {
    await api.post('/users/auth/logout')
    accept(null)
  }

  return { token, profile, landlord, restore, signIn, signOut, accept }
})
