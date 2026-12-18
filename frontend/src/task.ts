import { ref } from 'vue'
import { description } from './http'

export function useTask() {
  const busy = ref(false)
  const error = ref('')
  const notice = ref('')

  async function run(action: () => Promise<void>, confirmation = '') {
    if (busy.value) return
    busy.value = true
    error.value = ''
    notice.value = ''
    try {
      await action()
      notice.value = confirmation
    } catch (reason) {
      error.value = description(reason)
    } finally {
      busy.value = false
    }
  }

  return { busy, error, notice, run }
}
