import { writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { execFileSync } from 'node:child_process'
import { setTimeout as delay } from 'node:timers/promises'

const origin = process.env.KLUCHNIK_URL ?? 'http://localhost:8080'
const tag = randomUUID().slice(0, 9)
const password = 'Synthetic-demo-9123!'

function compose(...args) {
  return execFileSync('docker', ['compose', ...args], { encoding: 'utf8', timeout: 45000 }).trim()
}

async function invoke(method, path, session, body, expected) {
  const headers = {}
  if (session) headers.authorization = 'Bearer ' + session.accessToken
  if (body !== undefined && !(body instanceof FormData)) headers['content-type'] = 'application/json'
  const response = await fetch(origin + '/api/v1' + path, { method, headers,
    body: body === undefined || body instanceof FormData ? body : JSON.stringify(body), signal: AbortSignal.timeout(10000) })
  if (expected !== undefined) assert.equal(response.status, expected, method + ' ' + path)
  return response
}

async function register(role, label = role.toLowerCase()) {
  const response = await invoke('POST', '/users/auth/register', null, {
    role, email: label + '-resilience-' + tag + '@example.test',
    password, passwordConfirmation: password, name: 'Проверка', surname: 'Устойчивость',
  }, 200)
  return response.json()
}

async function retry(predicate) {
  for (let n = 0; n < 45; n++) {
    if (await predicate()) return
    await delay(800)
  }
  assert.fail('Изменение не отразилось за отведённое время')
}

const owner = await register('Landlord')
const renter = await register('Tenant')
const outsider = await register('Tenant', 'outside')
const facility = async name => (await invoke('POST', '/facilities', owner, {
  typeId: 1, name: name + ' ' + tag, price: 18000,
  address: { town: 'Казань', street: 'Учебная', houseNumber: '1' },
}, 201)).json()
const first = await facility('Бесплатный объект')
const second = await facility('Платный объект')
const subscribe = async () => (await invoke('POST', '/subscriptions/test-payment', owner, {
  facilityIds: [second.id], idempotencyKey: randomUUID(),
}, 200)).json()
await subscribe()
const days = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Moscow' })
const startDate = days.format(new Date())
const endDate = days.format(new Date(Date.now() + 46 * 86400_000))
const createDraft = async (id) => (await invoke('POST', '/facilities/' + id + '/rentals', owner,
  { startDate, endDate, monthlyPrice: 18000, paymentDay: 15 }, 201)).json()

const rental = await createDraft(second.id)
const invite = (await (await invoke('POST', '/rentals/' + rental.id + '/invitations', owner, undefined, 200)).json()).url.split('/').pop()
try {
  compose('stop', 'rabbitmq')
  await invoke('POST', '/rentals/invitations/accept', renter, { token: invite }, 200)
  assert.equal((await invoke('GET', '/chats/' + rental.id + '/messages', renter)).status, 404)
  await invoke('GET','/rentals/' + rental.id, outsider, undefined, 404)
  compose('restart','facility','chat')
} finally {
  compose('up', '-d', '--wait', 'rabbitmq')
}
await retry(async () => (await invoke('GET', '/chats/' + rental.id + '/messages', renter)).status === 200)
console.log('PASS subset T26 · persisted events survive RabbitMQ stop and resume')

assert.match(rental.id,/^[a-f0-9-]{36}$/)
const selectEvent = `SELECT "Id" FROM "Outbox" WHERE "EventType"='RentalStarted' AND "Payload"::jsonb->>'rentalId'='${rental.id}' AND "PublishedAt" IS NOT NULL;`
const scalar=(database,query)=>compose('exec','-T','postgres','psql','-v','ON_ERROR_STOP=1','-U','postgres','-d',database,'-Atc',query)
const eventId=scalar('kluchnik_facility',selectEvent)
assert.match(eventId,/^[a-f0-9-]{36}$/)
const inbox=`SELECT count(*) FROM "Inbox" WHERE "EventId"='${eventId}';`
await retry(async()=>scalar('kluchnik_chat',inbox)==='1')
const chatCount=`SELECT count(*) FROM "Chat" WHERE "RentalId"='${rental.id}';`
assert.equal(scalar('kluchnik_chat',chatCount),'1')
scalar('kluchnik_facility',`UPDATE "Outbox" SET "PublishedAt"=NULL WHERE "Id"='${eventId}';`)
await retry(async()=>scalar('kluchnik_facility',selectEvent)===eventId)
await delay(2000)
assert.equal(scalar('kluchnik_chat',inbox),'1')
assert.equal(scalar('kluchnik_chat',chatCount),'1')
console.log('PASS T12: replay leaves exactly one chat and inbox record')

const send = () => invoke('POST','/chats/' + rental.id + '/messages', renter,
  { text: 'Тест повторной доставки ' + tag, clientMessageId: randomUUID() }, 201)
const { HubConnectionBuilder, LogLevel } = createRequire(new URL('../frontend/package.json',import.meta.url))('@microsoft/signalr')
const connections = [owner,renter,outsider].map(actor => new HubConnectionBuilder()
  .withUrl(origin + '/hubs/notifications',{accessTokenFactory:()=>actor.accessToken})
  .configureLogging(LogLevel.None).build())
const deliveries = connections.map(() => [])
try {
  connections.forEach((connection,index) => connection.on('NotificationCreated', row => deliveries[index].push(row)))
  await Promise.all(connections.map(connection=>connection.start()))
  await send()
  await retry(async () => deliveries[0].some(row=>row.type==='MessageSent' && row.rentalId===rental.id))
  const notification=deliveries[0].find(row=>row.type==='MessageSent' && row.rentalId===rental.id)
  assert.equal(deliveries[0].filter(row=>row.eventId===notification.eventId).length,1)
  assert.ok(deliveries.slice(1).every(feed=>feed.every(row=>row.eventId!==notification.eventId)))
  const filtered=await (await invoke('GET','/users/notifications?category=Chat&unreadOnly=true',owner,undefined,200)).json()
  assert.ok(filtered.some(row=>row.id===notification.id))
  await invoke('GET','/chats/' + notification.targetId + '/messages',owner,undefined,200)
  await invoke('GET','/chats/' + notification.targetId + '/messages',outsider,undefined,404)
  await invoke('POST','/users/notifications/' + notification.id + '/read',outsider,undefined,404)
  await invoke('POST','/users/notifications/' + notification.id + '/read',owner,undefined,204)
  const unread=await (await invoke('GET','/users/notifications?category=Chat&unreadOnly=true',owner,undefined,200)).json()
  assert.ok(unread.every(row=>row.id!==notification.id))
} finally { await Promise.allSettled(connections.map(connection=>connection.stop())) }

await invoke('POST','/users/notifications/read-all', owner, undefined, 204)
assert.equal((await (await invoke('GET','/users/notifications/unread-count', owner, undefined, 200)).json()).count, 0)
console.log('PASS T22 · realtime recipient isolation, filters, target authorization, read and read-all')
const docs = '/rentals/' + rental.id + '/documents'
const specimen = '%PDF-1.7\nSynthetic expiry fixture'
const upload=new FormData()
upload.append('file',new Blob([specimen],{type:'application/pdf'}),'expiry.pdf')
upload.append('category','Contract')
const stored=await (await invoke('POST',docs,renter,upload,201)).json()
const file='/documents/' + stored.id + '/download'


assert.match(second.id, /^[0-9a-f-]{36}$/)
assert.match(owner.user.id, /^[0-9a-f-]{36}$/)
const sql = 'UPDATE "Subscription" SET "ExpireDate" = now() - interval \'1 hour\' WHERE "FacilityId" = \'' + second.id + "' AND \"UserId\" = '" + owner.user.id + "';"
compose('exec','-T','postgres','psql','-v','ON_ERROR_STOP=1','-U','postgres','-d','kluchnik_subscription','-c',sql)
const text = { text: 'Проверка доступа', clientMessageId: randomUUID() }
await invoke('POST','/chats/' + rental.id + '/messages', renter, text, 403)
await invoke('GET','/chats/' + rental.id + '/messages', renter, undefined, 200)
await invoke('PUT','/subscriptions/free-facility', owner, { facilityId: second.id }, 200)
await send()
await invoke('PUT','/subscriptions/free-facility', owner, { facilityId: first.id }, 200)
await invoke('POST','/chats/' + rental.id + '/messages', renter, text, 403)
await subscribe()
await send()
compose('exec','-T','postgres','psql','-v','ON_ERROR_STOP=1','-U','postgres','-d','kluchnik_subscription','-c',sql)
assert.equal(await (await invoke('GET',file,renter,undefined,200)).text(),specimen)
await invoke('POST','/rentals/' + rental.id + '/complete', owner, undefined, 204)
assert.equal(await (await invoke('GET',file,renter,undefined,200)).text(),specimen)
console.log('PASS T21 · expiry, read-only, free slot reassignment, renewal and termination')

const charge = await invoke('GET','/rentals/' + rental.id + '/rent-charges', owner, undefined, 200)
const before = await charge.json()
assert.equal(before.length, 1)
compose('restart','facility')
await retry(async () => {
  const response = await invoke('GET', '/rentals/' + rental.id + '/rent-charges', owner)
  return response.status === 200
})
const after = await (await invoke('GET', '/rentals/' + rental.id + '/rent-charges', owner, undefined, 200)).json()
assert.deepEqual(after, before)
console.log('PASS subset T18/T27 · persisted charge after restart')


const url='/reports/export?from=' + startDate + '&to=' + endDate
for (const format of ['xlsx','pdf']) {
  for (const [label,filter] of [['all',''],['one','&facilityId=' + second.id]]) {
    const response=await invoke('GET',url + '&format=' + format + filter,owner,undefined,200)
    writeFileSync('.local/mvp-report-' + label + '.' + format, Buffer.from(await response.arrayBuffer()))
  }
}
await invoke('GET',url + '&format=xlsx&facilityId=' + second.id,outsider,undefined,403)
console.log('T24 synthetic report artifacts ready for content comparison')
