<script setup lang="ts">
import { ArrowLeft } from 'lucide-vue-next'
import { computed, reactive } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import Brand from '../components/Brand.vue'
import Feedback from '../components/Feedback.vue'
import { api } from '../http'
import { inviteDestination } from '../format'
import { useSession } from '../session'
import { useTask } from '../task'

const session = useSession()
const route = useRoute()
const router = useRouter()
const { busy, error, notice, run } = useTask()
const form = reactive({
  email: typeof route.query.email === 'string' ? route.query.email : '',
  password: '', passwordConfirmation: '', name: '', surname: '', patronymic: '', phoneNumber: '', role: inviteDestination(route.query.next) === '/dashboard' ? 'Landlord' : 'Tenant', code: '',
})
const mode = route.path.slice(1)
const title = computed(() => ({
  login: 'С возвращением', register: 'Создать аккаунт', 'forgot-password': 'Восстановление пароля',
  'reset-password': 'Новый пароль',
})[mode] ?? 'Ключник')
const intro = computed(() => ({
  login: 'Войдите, чтобы управлять арендой в Ключнике.',
  register: 'Выберите свою роль и заполните данные для входа.',
  'forgot-password': 'Введите почту, которую указали при регистрации.',
  'reset-password': 'Введите код из письма и задайте новый пароль.',
})[mode])

async function submit() {
  if (mode === 'register' && form.password !== form.passwordConfirmation) {
    error.value = 'Пароли должны совпадать.'
    return
  }
  await run(async () => {
    if (mode === 'login' || mode === 'register') {
      await session.signIn(mode, mode === 'login' ? { email: form.email, password: form.password } : form)
      await router.replace(inviteDestination(route.query.next))
    } else if (mode === 'forgot-password') {
      await api.post('/users/auth/forgot-password', { email: form.email })
      await router.push({ path: '/reset-password', query: { email: form.email } })
    } else {
      await api.post('/users/auth/reset-password', { email: form.email, code: form.code, newPassword: form.password })
      notice.value = 'Пароль изменён.'
      await router.replace('/login')
    }
  })
}
</script>

<template>
  <main class="auth-page">
    <section class="auth-panel">
      <div class="auth-content">
        <Brand v-if="mode !== 'login'" />
        <div class="auth-heading">
          <h1>{{ title }}</h1>
          <p>{{ intro }}</p>
        </div>
        <form class="stack" @submit.prevent="submit">
          <template v-if="mode === 'register'">
            <fieldset>
              <legend>Роль</legend>
              <div class="role-options">
                <label><input v-model="form.role" type="radio" value="Landlord" /> Арендодатель</label>
                <label><input v-model="form.role" type="radio" value="Tenant" /> Арендатор</label>
              </div>
            </fieldset>
            <div class="form-grid">
              <label>Имя<input v-model.trim="form.name" autocomplete="given-name" maxlength="80" required /></label>
              <label>Фамилия<input v-model.trim="form.surname" autocomplete="family-name" maxlength="80" required /></label>
              <label>Отчество<input v-model.trim="form.patronymic" autocomplete="additional-name" maxlength="80" /></label>
              <label>Телефон<input v-model.trim="form.phoneNumber" type="tel" autocomplete="tel" maxlength="32" /></label>
            </div>
          </template>
          <label>Email<input v-model.trim="form.email" type="email" placeholder="name@example.com" autocomplete="email" maxlength="254" required /></label>
          <label v-if="mode === 'reset-password'">Код<input v-model.trim="form.code" autocomplete="one-time-code" inputmode="numeric" pattern="[0-9]{6}" maxlength="6" required /></label>
          <label v-if="mode !== 'forgot-password'">{{ mode === 'reset-password' ? 'Новый пароль' : 'Пароль' }}
            <input v-model="form.password" type="password" :autocomplete="mode === 'login' ? 'current-password' : 'new-password'"
              :minlength="mode === 'login' ? 1 : 10" maxlength="128" required />
          </label>
          <label v-if="mode === 'register'">Подтвердите пароль<input v-model="form.passwordConfirmation" type="password" autocomplete="new-password" minlength="10" maxlength="128" required /></label>
          <RouterLink v-if="mode === 'login'" class="auth-forgot" to="/forgot-password">Забыли пароль?</RouterLink>
          <Feedback :error="error" :notice="notice" />
          <button class="button primary auth-submit" :disabled="busy" type="submit">
            {{ busy ? 'Подождите…' : mode === 'login' ? 'Войти' : mode === 'register' ? 'Зарегистрироваться' : mode === 'forgot-password' ? 'Получить код' : 'Сохранить пароль' }}

          </button>
        </form>
        <p v-if="mode === 'login'" class="auth-footer">Нет аккаунта?
          <RouterLink :to="{ path: '/register', query: route.query.next ? { next: route.query.next } : {} }">Зарегистрироваться</RouterLink>
        </p>
        <RouterLink v-else class="auth-footer back" :to="{ path: '/login', query: route.query.next ? { next: route.query.next } : {} }">
          <ArrowLeft :size="16" aria-hidden="true" /> Вернуться ко входу
        </RouterLink>
      </div>
      <div class="auth-photo" role="presentation"></div>
    </section>
  </main>
</template>
