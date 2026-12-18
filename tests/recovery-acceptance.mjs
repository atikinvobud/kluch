import assert from 'node:assert/strict'
import { createHmac, randomUUID } from 'node:crypto'
import { readFileSync } from 'node:fs'
import { execFileSync } from 'node:child_process'
import { setTimeout as delay } from 'node:timers/promises'

const origin = process.env.KLUCHNIK_URL ?? 'http://localhost:8080'
const email = 'reset-' + randomUUID() + '@example.test'
const password = 'Synthetic-demo-9123!'
const newPassword = 'Synthetic-replaced-9423!'
const code = '150742'
const secret = readFileSync('.env','utf8').match(/^RECOVERY_KEY=([A-Za-z0-9+/=_-]+)\s*$/m)?.[1]
assert.ok(secret, 'Recovery key missing or formatted unexpectedly')
const mac = value => createHmac('sha256', secret).update(value).digest('hex').toUpperCase()
const normalized = email.toUpperCase()
const key = 'recovery:' + mac(normalized)
function redis(...args) {
  return execFileSync('docker',['compose','exec','-T','redis','redis-cli',...args],{encoding:'utf8'}).trim()
}
async function post(route,body) {
  for (let retry=0; retry<4; retry++) {
    const response = await fetch(origin + '/api/v1/users/auth/' + route,{method:'POST',
      headers:{'content-type':'application/json'},body:JSON.stringify(body),signal:AbortSignal.timeout(10000)})
    if (response.status !== 429) return response
    await delay(61000)
  }
  assert.fail('Auth rate limit did not reset')
}
const registration=await post('register',{email,password,passwordConfirmation:password,role:'Tenant',name:'Тест',surname:'Сброс'})
assert.equal(registration.status,200)
const { accessToken } = await registration.json()
const { ver } = JSON.parse(Buffer.from(accessToken.split('.')[1],'base64url').toString('utf8'))
function seed(ttl) {
  redis('HSET',key,'hash',mac(normalized+':'+code),'version',ver,'attempts','0')
  redis('EXPIRE',key,String(ttl))
}
async function reset(input) {
  return (await post('reset-password',{email,code:input,newPassword})).status
}
try {
  assert.equal((await post('forgot-password',{email:'unknown-' + email})).status,202)
  seed(1)
  await delay(1250)
  assert.equal(await reset(code),400)
  seed(900)
  for(let i=0;i<5;i++) assert.equal(await reset('999999'),400)
  assert.equal(await reset(code),400)
  seed(900)
  assert.equal(await reset(code),204)
  assert.equal(await reset(code),400)
  assert.equal((await post('login',{email,password})).status,401)
  assert.equal((await post('login',{email,password:newPassword})).status,200)
  console.log('PASS T02: synthetic recovery TTL, five attempts, single use and password rotation')
} finally { redis('DEL',key) }

