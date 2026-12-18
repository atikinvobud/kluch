import { createRouter, createWebHistory } from 'vue-router'
import type { Pinia } from 'pinia'
import { useSession } from './session'

export function makeRouter(pinia: Pinia) {
  const router = createRouter({
    history: createWebHistory(),
    scrollBehavior: () => ({ top: 0 }),
    routes: [
      { path: '/', redirect: '/dashboard' },
      { path: '/login', component: () => import('./views/Auth.vue'), meta: { guest: true, title: 'Вход' } },
      { path: '/register', component: () => import('./views/Auth.vue'), meta: { guest: true, title: 'Регистрация' } },
      { path: '/forgot-password', component: () => import('./views/Auth.vue'), meta: { guest: true, title: 'Восстановление пароля' } },
      { path: '/reset-password', component: () => import('./views/Auth.vue'), meta: { guest: true, title: 'Новый пароль' } },
      { path: '/invite/:token', component: () => import('./views/Invite.vue'), meta: { title: 'Приглашение' } },
      { path: '/dashboard', component: () => import('./views/Dashboard.vue'), meta: { title: 'Обзор' } },
      { path: '/facilities', component: () => import('./views/Facilities.vue'), meta: { title: 'Объекты' } },
      { path: '/facilities/new', component: () => import('./views/Facility.vue'), meta: { owner: true, title: 'Новый объект' } },
      { path: '/facilities/:id', component: () => import('./views/Facility.vue'), meta: { title: 'Объект' } },
      { path: '/rentals', component: () => import('./views/Rentals.vue'), meta: { title: 'Аренда' } },
      { path: '/rentals/:id', component: () => import('./views/Rental.vue'), meta: { title: 'Период аренды' } },
      { path: '/tenants', component: () => import('./views/Tenants.vue'), meta: { owner: true, title: 'Жильцы' } },
      { path: '/messages/:id?', component: () => import('./views/Chat.vue'), meta: { title: 'Сообщения' } },
      { path: '/requests/:id?', component: () => import('./views/Requests.vue'), meta: { title: 'Заявки' } },
      { path: '/documents', component: () => import('./views/Records.vue'), meta: { title: 'Документы' } },
      { path: '/payments', component: () => import('./views/Records.vue'), meta: { title: 'Платежи' } },
      { path: '/calendar', component: () => import('./views/Calendar.vue'), meta: { title: 'Календарь' } },
      { path: '/analytics', component: () => import('./views/Dashboard.vue'), meta: { owner: true, title: 'Аналитика' } },
      { path: '/reports', component: () => import('./views/Reports.vue'), meta: { owner: true, title: 'Отчёты' } },
      { path: '/subscriptions', component: () => import('./views/Subscriptions.vue'), meta: { owner: true, title: 'Подписка' } },
      { path: '/notifications', component: () => import('./views/Notifications.vue'), meta: { title: 'Уведомления' } },
      { path: '/profile', component: () => import('./views/Profile.vue'), meta: { title: 'Профиль' } },
      { path: '/:pathMatch(.*)*', component: () => import('./views/Missing.vue'), meta: { title: 'Страница не найдена' } },
    ],
  })

  router.beforeEach(async to => {
    const session = useSession(pinia)
    if (!session.profile) await session.restore()
    if (!to.meta.guest && !session.profile)
      return { path: '/login', query: to.path.startsWith('/invite/') ? { next: to.path } : {} }
    if (to.meta.owner && !session.landlord) return { path: '/dashboard' }
    if (to.meta.guest && session.profile) return { path: '/dashboard' }
  })
  router.afterEach(to => { document.title = String(to.meta.title ?? '') + ' · Ключник' })
  return router
}
