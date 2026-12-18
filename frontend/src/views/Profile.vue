<script setup lang="ts">
import { KeyRound } from 'lucide-vue-next'
import { onMounted, reactive } from 'vue'
import { useRouter } from 'vue-router'
import Feedback from '../components/Feedback.vue'
import { api } from '../http'
import { label } from '../format'
import { useSession } from '../session'
import { useTask } from '../task'
import type { Profile, Session } from '../types'

const session = useSession()
const router = useRouter()
const profile = reactive({ name: '', surname: '', patronymic: '', phoneNumber: '', avatar: '' })
const passwords = reactive({ currentPassword: '', newPassword: '' })
const emails = reactive({ currentPassword: '', newEmail: '' })
const deletion = reactive({ password: '' })
const { busy, error, notice, run } = useTask()

function assign(data: Profile) {
  session.profile = data
  profile.name = data.name
  profile.surname = data.surname
  profile.patronymic = data.patronymic ?? ''
  profile.phoneNumber = data.phoneNumber ?? ''
  profile.avatar = data.avatar ?? ''
}
onMounted(() => { void run(async () => { assign((await api.get<Profile>('/users/me')).data) }) })

function save() {
  void run(async () => { assign((await api.patch<Profile>('/users/me', profile)).data) }, 'Профиль сохранён.')
}

function change(kind: 'email' | 'password') {
  void run(async () => {
    const { data } = await api.post<Session>('/users/me/change-' + kind, kind === 'email' ? emails : passwords)
    session.accept(data)
    assign(data.user)
    passwords.currentPassword = ''
    passwords.newPassword = ''
    emails.currentPassword = ''
    emails.newEmail = ''
  }, kind === 'email' ? 'Email изменён.' : 'Пароль изменён.')
}

function remove() {
  if (!window.confirm('Удалить аккаунт? Доступ к нему будет закрыт.')) return
  void run(async () => {
    await api.delete('/users/me', { data: deletion })
    session.accept(null)
    await router.replace('/login')
  })
}
</script>

<template>
  <header class="page-intro"><div><h1>Профиль</h1><p class="subtle">Личные данные и параметры входа.</p></div><span class="badge">{{ label(session.profile?.role) }}</span></header>
  <div class="stack">
    <Feedback :busy="busy" :error="error" :notice="notice" />
    <form class="panel stripes stack" @submit.prevent="save">
      <div class="actions"><span class="avatar" aria-hidden="true">{{ profile.name.slice(0, 1) }}{{ profile.surname.slice(0, 1) }}</span>
        <div><h2>{{ profile.name }} {{ profile.surname }}</h2><p class="subtle">{{ session.profile?.email }}</p></div></div>
      <div class="form-grid">
        <label>Имя<input v-model.trim="profile.name" autocomplete="given-name" maxlength="80" required /></label>
        <label>Фамилия<input v-model.trim="profile.surname" autocomplete="family-name" maxlength="80" required /></label>
        <label>Отчество<input v-model.trim="profile.patronymic" autocomplete="additional-name" maxlength="80" /></label>
        <label>Телефон<input v-model.trim="profile.phoneNumber" type="tel" autocomplete="tel" maxlength="32" /></label>
        <label>Аватар<select v-model="profile.avatar"><option value="">Инициалы</option><option value="key">Ключ</option><option value="house">Дом</option><option value="person">Профиль</option></select></label>
      </div>
      <div><button class="button primary" :disabled="busy">Сохранить профиль</button></div>
    </form>
    <div class="grid">
      <form class="panel stack" @submit.prevent="change('email')">
        <h2>Изменить email</h2><label>Новый email<input v-model.trim="emails.newEmail" type="email" autocomplete="email" required /></label>
        <label>Текущий пароль для смены email<input v-model="emails.currentPassword" type="password" maxlength="128" autocomplete="current-password" required /></label>
        <div><button class="button" :disabled="busy">Изменить email</button></div>
      </form>
      <form class="panel stack" @submit.prevent="change('password')">
        <h2><KeyRound class="inline" :size="18" /> Изменить пароль</h2>
        <label>Текущий пароль<input v-model="passwords.currentPassword" type="password" autocomplete="current-password" maxlength="128" required /></label>
        <label>Новый пароль<input v-model="passwords.newPassword" type="password" autocomplete="new-password" minlength="10" maxlength="128" required /></label>
        <div><button class="button" :disabled="busy">Изменить пароль</button></div>
      </form>
    </div>
    <details class="panel"><summary class="danger">Удаление аккаунта</summary>
      <form class="stack mt-4" @submit.prevent="remove"><label>Пароль для подтверждения<input v-model="deletion.password" type="password" maxlength="128" autocomplete="current-password" required /></label>
        <div><button class="button danger" :disabled="busy">Удалить аккаунт</button></div></form>
    </details>
  </div>
</template>
