import { expect, test, type BrowserContext, type WebSocketRoute } from '@playwright/test'
import { readFile } from 'node:fs/promises'
import path from 'node:path'
import { randomUUID } from 'node:crypto'

async function mountBuiltClient(context: BrowserContext, origin: string) {
  const directory = process.env.KLUCHNIK_TEST_DIST
  if (!directory) return
  const root = path.resolve(directory)
  await context.route(origin + '/**', async route => {
    const url = new URL(route.request().url())
    const pathname = url.pathname
    if (pathname.startsWith('/api/') || pathname.startsWith('/hubs/') || pathname === '/health' ||
      route.request().method() !== 'GET') return route.continue()
    const file = path.resolve(root, pathname.startsWith('/assets/') || pathname === '/interior.png'
      ? '.' + pathname : 'index.html')
    if (!file.startsWith(root + path.sep)) return route.abort()
    try {
      const ext = path.extname(file)
      const contentType = ext === '.js' ? 'text/javascript' : ext === '.css' ? 'text/css'
        : ext === '.png' ? 'image/png' : 'text/html'
      return await route.fulfill({ contentType, body: await readFile(file) })
    } catch { return route.abort() }
  })
}
test('desktop and mobile sessions accept a rental and exchange a message', async ({ browser, baseURL }) => {
  test.setTimeout(75_000)
  const ownerContext = await browser.newContext({ baseURL, viewport: { width: 1280, height: 900 } })
  const tenantContext = await browser.newContext({ baseURL, viewport: { width: 390, height: 844 } })
  try {
    if (baseURL) await Promise.all([mountBuiltClient(ownerContext, baseURL), mountBuiltClient(tenantContext, baseURL)])
    const owner = await ownerContext.newPage()
    const tenant = await tenantContext.newPage()
    const chatConnections: WebSocketRoute[] = []
    await tenant.routeWebSocket(url => url.pathname === '/hubs/chat', route => {
      route.connectToServer()
      chatConnections.push(route)
    })
    const unique = randomUUID().slice(0, 8)
    const password = 'Synthetic-demo-9123!'

    async function register(page: typeof owner, side: 'Арендодатель' | 'Арендатор', email: string) {
      await page.goto('/register')
      await page.getByLabel(side, { exact: true }).check()
      await page.getByLabel('Имя', { exact: true }).fill('Тест')
      await page.getByLabel('Фамилия', { exact: true }).fill('Ключник')
      await page.getByLabel('Email', { exact: true }).fill(email)
      await page.getByLabel('Пароль', { exact: true }).fill(password)
      await page.getByLabel('Подтвердите пароль', { exact: true }).fill(password)
      await page.getByRole('button', { name: 'Зарегистрироваться' }).click()
      await expect(page.getByRole('heading', { name: /Здравствуйте/ })).toBeVisible()
    }

    await register(owner, 'Арендодатель', 'desktop-' + unique + '@example.test')
    await register(tenant, 'Арендатор', 'mobile-' + unique + '@example.test')
    await owner.getByRole('link', { name: 'Добавить объект' }).click()
    await owner.getByLabel('Название').fill('Квартира ' + unique)
    await owner.getByLabel('Город').fill('Казань')
    await owner.getByLabel('Улица').fill('Учебная')
    await owner.getByLabel('Дом', { exact: true }).fill('5')
    await owner.getByLabel('Месячная стоимость, ₽').fill('20000')
    await owner.getByRole('button', { name: 'Сохранить', exact: true }).click()
    await expect(owner.getByRole('heading', { name: 'Квартира ' + unique })).toBeVisible()
    await owner.getByRole('link', { name: 'Создать аренду' }).click()

    const moscow = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Moscow' })
    const today = Date.now()
    await owner.getByLabel('Начало аренды').fill(moscow.format(new Date(today)))
    await owner.getByLabel('Окончание аренды').fill(moscow.format(new Date(today + 35 * 86400_000)))
    await owner.getByRole('button', { name: 'Сохранить черновик' }).click()
    await owner.getByRole('button', { name: 'Создать приглашение' }).click()
    const invite = owner.getByLabel('Одноразовая ссылка')
    await expect(invite).toHaveValue(/^http.*\/invite\/[A-F0-9]{64}$/)
    await tenant.goto(await invite.inputValue())
    await tenant.getByRole('button', { name: 'Принять приглашение' }).click()
    await expect(tenant.getByRole('heading', { name: 'Квартира ' + unique })).toBeVisible()
    await expect(tenant.getByText('Активна', { exact: true })).toBeVisible()

    const rentalUrl = new URL(tenant.url()).pathname
    await owner.reload()
    await owner.getByRole('link', { name: 'Чат', exact: true }).click()
    await tenant.getByRole('link', { name: 'Чат', exact: true }).click()
    for (const page of [owner, tenant]) {
      await expect(async () => {
        if (await page.getByRole('button', { name: 'Обновить', exact: true }).isVisible()) {
          await page.getByRole('button', { name: 'Обновить', exact: true }).click()
        }
        await expect(page.getByLabel('Сообщение', { exact: true })).toBeVisible({ timeout: 1500 })
      }).toPass({ timeout: 15000 })
      await expect(page.getByText('На связи', { exact: true })).toBeVisible()
    }
    await owner.getByLabel('Сообщение', { exact: true }).fill('Сообщение из браузера ' + unique)
    await owner.getByRole('button', { name: 'Отправить' }).click()
    await expect(tenant.getByText('Сообщение из браузера ' + unique, { exact: true })).toBeVisible()
    const filename = 'e2e-' + unique + '.pdf'
    const pdf = { name: filename, mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.7\nSynthetic acceptance fixture') }
    await owner.locator('input[type="file"]').setInputFiles(pdf)
    await owner.getByRole('button', { name: 'Отправить' }).click()
    await expect(tenant.getByRole('button', { name: filename })).toBeVisible()

    const photoName='e2e-' + unique + '.png'
    await owner.locator('input[type="file"]').setInputFiles({
      name:photoName,
      mimeType:'image/png',
      buffer:Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/lYQAAAAASUVORK5CYII=','base64'),
    })
    await owner.getByRole('button',{name:'Отправить'}).click()
    await expect(tenant.getByRole('img',{name:photoName})).toBeVisible()

    await expect.poll(() => chatConnections.length).toBeGreaterThan(0)
    const previousSockets=chatConnections.length
    await chatConnections.at(-1)!.close({code:1012,reason:'Synthetic reconnect check'})
    await expect.poll(() => chatConnections.length, { timeout: 15_000 }).toBeGreaterThan(previousSockets)
    await expect(tenant.getByText('На связи',{exact:true})).toBeVisible()
    await expect(tenant.getByText('Сообщение из браузера ' + unique,{exact:true})).toHaveCount(1)
    await owner.getByLabel('Сообщение',{exact:true}).fill('После переподключения ' + unique)
    await owner.getByRole('button',{name:'Отправить'}).click()
    await expect(tenant.getByText('После переподключения ' + unique,{exact:true})).toHaveCount(1)
    const received = owner.locator('article').filter({ hasText: 'После переподключения ' + unique })
    await expect(received.getByText('Прочитано',{exact:true})).toBeVisible()

    await tenant.goto(rentalUrl)
    await tenant.getByLabel('Документ', { exact: true }).setInputFiles(pdf)
    await tenant.getByRole('button', { name: 'Загрузить', exact: true }).click()
    await expect(tenant.getByText(filename, {exact:true})).toBeVisible()
    await owner.goto(rentalUrl)
    await expect(owner.getByText(filename, {exact:true})).toBeVisible()

    await tenant.getByRole('link',{name:'Заявки по аренде'}).click()
    await tenant.getByRole('button',{name:'Новая заявка'}).click()
    const requestForm = tenant.locator('form').filter({ has: tenant.getByRole('heading', { name: 'Создать заявку' }) })
    await requestForm.getByRole('combobox').first().selectOption(rentalUrl.split('/').pop()!)
    await tenant.getByLabel('Название',{exact:true}).fill('Заявка ' + unique)
    await tenant.getByLabel('Описание',{exact:true}).fill('Тестовый сценарий аренды')
    await tenant.getByRole('button',{name:'Создать',exact:true}).click()
    await expect(tenant.getByRole('heading',{name:'Заявка ' + unique})).toBeVisible()

    await tenant.goto(rentalUrl)
    await tenant.getByRole('link',{name:'Начисления',exact:true}).click()
    await tenant.getByRole('button',{name:'Отметить перевод'}).click()
    await expect(tenant.getByText('На подтверждении',{exact:true})).toBeVisible()
    await owner.getByRole('link',{name:'Начисления',exact:true}).click()
    await owner.getByRole('button',{name:'Подтвердить оплату'}).click()
    await expect(owner.getByText('Оплачено',{exact:true})).toBeVisible()
    await owner.goto('/reports')
    const exported = owner.waitForEvent('download')
    await owner.getByRole('button',{name:'Скачать отчёт'}).click()
    expect((await exported).suggestedFilename()).toMatch(/\.xlsx$/)

    await owner.goto('/facilities/new')
    await owner.getByLabel('Название').fill('Вторая квартира ' + unique)
    await owner.getByLabel('Город').fill('Казань')
    await owner.getByLabel('Улица').fill('Учебная')
    await owner.getByLabel('Дом', { exact: true }).fill('7')
    await owner.getByLabel('Месячная стоимость, ₽').fill('22000')
    await owner.getByRole('button',{name:'Сохранить',exact:true}).click()
    await expect(owner.getByRole('heading',{name:'Вторая квартира ' + unique})).toBeVisible()
    await owner.goto('/subscriptions')
    await owner.getByRole('checkbox',{name:'Активировать'}).check()
    await owner.getByRole('button',{name:/Тестовая оплата/}).click()
    await expect(owner.getByRole('checkbox',{name:'Продлить'})).toBeVisible()

    await owner.goto(rentalUrl)
    owner.once('dialog', dialog => dialog.accept())
    await owner.getByRole('button',{name:'Завершить аренду',exact:true}).click()
    await expect(owner.getByText('Завершена', {exact:true})).toBeVisible()
    await owner.goto('/facilities')
    await owner.getByRole('link').filter({ has: owner.getByRole('heading',{name:'Квартира ' + unique,exact:true}) }).click()
    await owner.getByRole('link',{name:'Создать аренду'}).click()
    await owner.getByLabel('Начало аренды').fill(moscow.format(new Date(today)))
    await owner.getByLabel('Окончание аренды').fill(moscow.format(new Date(today + 35 * 86400_000)))
    await owner.getByRole('button',{name:'Сохранить черновик'}).click()
    await owner.getByRole('button',{name:'Создать приглашение'}).click()
    const replacementInvite=owner.getByLabel('Одноразовая ссылка')
    await expect(replacementInvite).toHaveValue(/^http/)
    const replacementContext=await browser.newContext({baseURL,viewport:{width:390,height:844}})
    try {
      const replacement=await replacementContext.newPage()
      await register(replacement,'Арендатор','replacement-' + unique + '@example.test')
      await replacement.goto(await replacementInvite.inputValue())
      await replacement.getByRole('button',{name:'Принять приглашение'}).click()
      await expect(replacement.getByText('Активна',{exact:true})).toBeVisible()
      await expect(replacement.getByRole('heading',{name:'Общие документы'})).toBeVisible()
      await expect(replacement.getByText(filename,{exact:true})).toHaveCount(0)
      await tenant.goto(rentalUrl)
      await expect(tenant.getByText(filename,{exact:true})).toBeVisible()
    } finally { await replacementContext.close() }

    expect(await tenant.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390)
  } finally {
    await Promise.all([ownerContext.close(), tenantContext.close()])
  }
})


test('sign-in and registration fit desktop and mobile', async ({ browser, baseURL }) => {
  for (const viewport of [{ width: 1280, height: 900 }, { width: 390, height: 844 }]) {
    const context = await browser.newContext({ baseURL, viewport })
    try {
      if (baseURL) await mountBuiltClient(context, baseURL)
      const page = await context.newPage()
      await page.goto('/login')
      await expect(page.getByRole('heading', { name: 'С возвращением' })).toBeVisible({ timeout: 12000 })
      await expect(page.getByLabel('Email', { exact: true })).toBeVisible()
      await page.getByRole('link', { name: 'Зарегистрироваться' }).click()
      await expect(page.getByRole('heading', { name: 'Создать аккаунт' })).toBeVisible()
      await page.getByRole('radio', { name: 'Арендатор', exact: true }).check()
      await expect(page.getByRole('radio', { name: 'Арендатор', exact: true })).toBeChecked()
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(viewport.width)
    } finally { await context.close() }
  }
})
