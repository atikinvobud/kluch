import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { setTimeout as delay } from 'node:timers/promises'

const origin = process.env.KLUCHNIK_URL ?? 'http://localhost:8080'
const count = 50
const credentials = process.env.KLUCHNIK_LOAD_ACCOUNTS ? JSON.parse(process.env.KLUCHNIK_LOAD_ACCOUNTS) : null
const suffix = randomUUID().slice(0, 8)
const password = 'Synthetic-demo-9123!'

async function getSession(user) {
  const path = credentials ? 'login' : 'register'
  for (let attempt = 0; attempt < 6; attempt++) {
    const response = await fetch(origin + '/api/v1/users/auth/' + path, {
      method: 'POST', headers: { 'content-type': 'application/json' },
      body: JSON.stringify(user), signal: AbortSignal.timeout(10000),
    })
    if (response.status === 429) { await delay(61000); continue }
    assert.equal(response.status, 200, 'Prepare load account')
    return (await response.json()).accessToken
  }
  throw new Error('Время ожидания лимита регистрации истекло.')
}

const tokens = []
for (let i = 0; i < count; i++) {
  tokens.push(await getSession(credentials ? credentials[i] : {
    email: 'load-' + suffix + '-' + i + '@example.test', password, passwordConfirmation: password,
    name: 'Тест', surname: 'Нагрузка', role: 'Landlord',
  }))
}

const readings = await Promise.all(tokens.map(async (token, i) => {
  await delay(100 * i)
  const start = performance.now()
  try {
    const response = await fetch(origin + '/api/v1/facilities', {
      headers: { authorization: 'Bearer ' + token }, signal: AbortSignal.timeout(5000),
    })
    await response.arrayBuffer()
    return { ms: performance.now() - start, ok: response.ok }
  } catch { return { ms: performance.now() - start, ok: false } }
}))
const maxMs = Math.round(Math.max(...readings.map(r => r.ms)) * 10) / 10
const meanMs = Math.round(readings.reduce((sum, r) => sum + r.ms, 0) / count * 10) / 10
const errorPercent = readings.filter(r => !r.ok).length / count * 100
console.log(JSON.stringify({ date: new Date().toISOString(), path: '/api/v1/facilities', users: count, rampUpMs: 5000,
  maxMs, meanMs, errorPercent, status: maxMs <= 1000 && errorPercent <= 1 ? 'PASS' : 'FAIL' }, null, 2))
assert.ok(maxMs <= 1000 && errorPercent <= 1)

