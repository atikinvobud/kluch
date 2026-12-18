import { createRequire } from 'node:module'
import { execFileSync } from 'node:child_process'
function sqlFixture(input) {
  execFileSync('docker',['compose','exec','-T','postgres','psql','-X','-qAt','-v','ON_ERROR_STOP=1','-U','postgres','-d','kluchnik_facility'],{input,encoding:'utf8'})
}
import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { setTimeout as delay } from 'node:timers/promises'

const origin = process.env.KLUCHNIK_URL ?? 'http://localhost:8080'
const password = 'Synthetic-demo-9123!'
const suffix = randomUUID().slice(0, 10)
const call = async (method, path, session, body, extraHeaders = {}, retry = 0) => {
  const headers = { ...extraHeaders }
  if (session?.accessToken) headers.authorization = 'Bearer ' + session.accessToken
  if (body && !(body instanceof FormData)) headers['content-type'] = 'application/json'
  const response = await fetch(origin + '/api/v1' + path, {
    method, headers, body: body instanceof FormData || body === undefined ? body : JSON.stringify(body),
    signal: AbortSignal.timeout(10000),
  })
  if (response.status === 429 && retry < 2) {
    await delay(61000)
    return call(method, path, session, body, extraHeaders, retry + 1)
  }
  let data
  if (response.headers.get('content-type')?.includes('json')) data = await response.json()
  else if (response.status !== 204) data = new Uint8Array(await response.arrayBuffer())
  return { status: response.status, data, headers: response.headers }
}

function expect(result, expected, message) {
  assert.equal(result.status, expected, message + (result.status >= 400 && result.data?.title ? ' · ' + result.data.title : ''))
  return result.data
}

async function register(role, name) {
  const email = name.toLowerCase() + '-' + suffix + '@example.test'
  const body = { email, role, name, surname: 'Тест', password, passwordConfirmation: password }
  const response = await call('POST', '/users/auth/register', null, body)
  const session = expect(response, 200, 'Registration ' + role)
  return { ...session, email, cookie: response.headers.getSetCookie()[0].split(';')[0] }
}

let failures = 0
async function extra(name, action) {
  try { await action(); console.log('PASS ' + name) }
  catch (error) { failures++; console.error('FAIL ' + name + ': ' + error.message) }
}

const gid = await fetch(origin + '/health')
assert.equal(gid.status, 200)
let owner = await register('Landlord', 'Owner')
const tenant = await register('Tenant', 'Tenant')
const next = await register('Tenant', 'Next')
expect(await call('POST','/users/auth/register', null, {
  email: owner.email, role: 'Landlord', name: 'Owner', surname: 'Test', password, passwordConfirmation: password,
}), 409, 'Duplicate registration')
expect(await call('POST','/users/auth/register', null, {
  email: 'short-' + suffix + '@example.test', role: 'Tenant', name: 'Bad', surname: 'Test', password: 'short', passwordConfirmation: 'short',
}), 400, 'Weak password')
console.log('PASS T01 · registration, duplicate account and password validation')

const cookie = owner.cookie
expect(await call('POST','/users/auth/refresh', null, undefined, { cookie, origin: 'https://other.invalid' }), 403, 'Cross-origin refresh')
const refreshed = await call('POST','/users/auth/refresh', null, undefined, { cookie, origin })
owner = { ...owner, ...expect(refreshed, 200, 'Refresh rotation'), cookie: refreshed.headers.getSetCookie()[0].split(';')[0] }
expect(await call('POST','/users/auth/refresh', null, undefined, { cookie, origin }), 401, 'Refresh replay')
expect(await call('GET','/users/me', null, undefined, { 'x-user-id': owner.user.id }), 401, 'Spoof header')
expect(await call('GET','/users/me', { accessToken: owner.accessToken.slice(0, -8) + 'abcdefgh' }), 401, 'Tampered token')
assert.equal(expect(await call('GET','/users/me', owner), 200, 'Own profile').id, owner.user.id)
console.log('PASS subset T02/T03/T28 · CSRF, refresh rotation, replay, JWT verification and profile')

const facilityInput = {
  typeId: 1, name: 'Тестовая квартира ' + suffix, price: 25000,
  address: { town: 'Казань', street: 'Учебная', houseNumber: '12' },
}
expect(await call('POST','/facilities', tenant, facilityInput), 403, 'Tenant facility creation')
const create = async name => expect(await call('POST','/facilities', owner, { ...facilityInput, name }), 201, 'Create facility')
const f = await create(facilityInput.name)
const second = await create('Второй объект ' + suffix)
const third = await create('Третий объект ' + suffix)
expect(await call('GET','/facilities/' + f.id, next, undefined, { 'x-user-id': owner.user.id }), 404, 'Unrelated facility')
const updated = expect(await call('PATCH','/facilities/' + f.id, owner, { ...facilityInput, version: f.version, description: 'Проверка обновления' }), 200, 'Edit free facility')
expect(await call('PATCH','/facilities/' + f.id, owner, { ...facilityInput, version: f.version }), 409, 'Stale facility version')
assert.equal(updated.description, 'Проверка обновления')
expect(await call('PATCH','/facilities/' + second.id, owner, { ...facilityInput, version: second.version }), 403, 'Unpaid facility')
assert.equal(expect(await call('GET','/subscriptions', owner), 200, 'Get subscription').freeFacilityId, f.id)
const payment = { facilityIds: [second.id, third.id], idempotencyKey: randomUUID() }
const receipt = expect(await call('POST','/subscriptions/test-payment', owner, payment), 200, 'Simulate payment')
assert.equal(receipt.total, 400)
assert.equal(receipt.simulated, true)
const historyBefore = expect(await call('GET','/subscriptions/history',owner),200,'History before retry')
assert.deepEqual(expect(await call('POST','/subscriptions/test-payment', owner, payment), 200, 'Repeated payment').payments.map(x => x.id).sort(), receipt.payments.map(x => x.id).sort())
expect(await call('PATCH','/facilities/' + second.id, owner, { ...facilityInput, version: second.version }), 200, 'Paid access')
assert.deepEqual(expect(await call('GET','/subscriptions/history',owner),200,'History after retry'),historyBefore)
console.log('PASS T20 and subset T04/T21 · facility permissions, free slot, paid access and idempotency')

const today = new Date()
const day = d => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Moscow' }).format(d)
const startDate = day(today)
const endDate = day(new Date(today.getTime() + 40 * 86400_000))
const createRental = async obj => expect(await call('POST','/facilities/' + obj.id + '/rentals', owner,
  { startDate, endDate, monthlyPrice: 23500, paymentDay: 31 }), 201, 'Create draft')
const invite = async rental => expect(await call('POST','/rentals/' + rental.id + '/invitations', owner), 200, 'Generate invitation').url.split('/').pop()
const pending = await createRental(f)
const firstToken = await invite(pending)
const token = await invite(pending)
expect(await call('POST','/rentals/invitations/preview', null, { token }), 401, 'Preview requires authentication')
expect(await call('POST','/rentals/invitations/preview', owner, { token }), 403, 'Preview tenant role')
expect(await call('POST','/rentals/invitations/preview', tenant, { token: firstToken }), 404, 'Reissued invite invalidates previous')
expect(await call('POST','/rentals/invitations/preview', tenant, { token }), 200, 'Preview')
const contested = await Promise.all([tenant, next].map(session => call('POST','/rentals/invitations/accept', session, { token })))
assert.deepEqual(contested.map(x => x.status).sort(), [200, 404])
const winner = contested[0].status === 200 ? tenant : next
const loser = winner === tenant ? next : tenant
expect(await call('GET','/rentals/' + pending.id, loser), 404, 'Unrelated period')
expect(await call('POST','/rentals/invitations/accept', loser, { token }), 404, 'Replay')
expect(await call('DELETE','/facilities/' + f.id, owner), 409, 'Active facility deletion')
const secondRental = await createRental(second)
const secondInvite = await invite(secondRental)
expect(await call('POST','/rentals/invitations/accept', winner, { token: secondInvite }), 200, 'Tenant at a second facility')
assert.equal(expect(await call('GET','/facilities', winner), 200, 'Tenant lists two facilities').length, 2)
console.log('PASS T06/T07 and subset T05/T08 · atomic tenancy, role checks and two concurrent rentals')

const charges = expect(await call('GET','/rentals/' + pending.id + '/rent-charges', winner), 200, 'Read charges')
assert.equal(charges.length, 1)
assert.equal(charges[0].amount, 23500)
const chargePath = '/rent-charges/' + charges[0].id
expect(await call('POST', chargePath + '/mark-paid', loser), 404, 'Unrelated rent charge')
expect(await call('POST', chargePath + '/mark-paid', winner), 200, 'Mark rent payment')
assert.equal(expect(await call('POST', chargePath + '/confirm', owner), 200, 'Confirm rent payment').status, 'Paid')
console.log('PASS T19 and subset T18 · automatic monthly charge and payment workflow')

const docForm = (type = 'application/pdf', text = '%PDF-1.7\nSynthetic document') => {
  const form = new FormData()
  form.append('file', new Blob([text], { type }), 'synthetic.pdf')
  form.append('category', 'Contract')
  return form
}
const sharedPath = '/rentals/' + pending.id + '/documents'
const privatePath = '/facilities/' + f.id + '/documents'
expect(await call('POST', sharedPath, winner, docForm('application/pdf','No PDF signature')), 400, 'File signature')
const shared = expect(await call('POST', sharedPath, winner, docForm()), 201, 'Shared PDF upload')
const privateDoc = expect(await call('POST', privatePath, owner, docForm()), 201, 'Private PDF upload')
const filePath = id => '/documents/' + id + '/download'
assert.equal(new TextDecoder().decode(expect(await call('GET', filePath(shared.id), owner), 200, 'Shared download')).startsWith('%PDF'), true)
expect(await call('GET', filePath(shared.id), loser), 404, 'Unrelated shared document')
expect(await call('GET', filePath(privateDoc.id), winner), 404, 'Private document invisible')
assert.equal(new TextDecoder().decode(expect(await call('GET', sharedPath + '/archive', winner), 200, 'Shared ZIP').slice(0, 2)), 'PK')
expect(await call('GET', sharedPath + '/archive', loser), 404, 'Unrelated ZIP')
console.log('PASS subset T09/T28 · PDF validation, GridFS files, private and shared scope, ZIP')

const request = expect(await call('POST','/rentals/' + pending.id + '/requests', winner,
  { name: 'Проверка крана', description: 'Синтетическое описание', categoryId: 1, priority: 'Normal' }), 201, 'Create maintenance request')
const requestPath = '/requests/' + request.id
expect(await call('GET', requestPath, loser), 404, 'Unrelated maintenance request')
let v = request.version
for (const [status, actor] of [['Accepted', owner],['InProgress', owner],['Resolved', owner],['InProgress', winner],['Resolved', owner],['Closed', winner]]) {
  v = expect(await call('POST', requestPath + '/transition', actor, { status, version: v }), 200, 'Transition ' + status).version
}
expect(await call('POST', requestPath + '/comments', winner, { text: 'Тестовый комментарий' }), 201, 'Comment')
console.log('PASS subset T16/T17 · request state machine and comments')

const messages = '/chats/' + pending.id + '/messages'
let chat
for (let i = 0; i < 20; i++) {
  chat = await call('GET', messages, winner)
  if (chat.status === 200) break
  await new Promise(resolve => setTimeout(resolve, 500))
}
expect(chat, 200, 'Chat provisioned from RabbitMQ')
expect(await call('GET', messages, loser), 404, 'Unrelated chat')
const text = { text: 'Проверка чата ' + suffix, clientMessageId: randomUUID() }
const msg = expect(await call('POST', messages, winner, text), 201, 'Send message')
assert.equal(expect(await call('POST', messages, winner, text), 200, 'Idempotent message').id, msg.id)
expect(await call('PATCH', messages + '/' + msg.id, owner, { text: 'Недопустимо' }), 404, 'Cannot edit another user message')
expect(await call('POST', messages + '/' + msg.id + '/read', owner), 204, 'Read receipt')
assert.equal(expect(await call('GET', messages + '/search?q=' + suffix, owner), 200, 'Search')[0].id, msg.id)
await extra('T14', async () => {
  const reply = expect(await call('POST', messages, owner, { text: 'reply-' + suffix, replyToId: msg.id, clientMessageId: randomUUID() }), 201, 'Reply')
  assert.equal(reply.replyToMessageId, msg.id)
  const chatPath = '/chats/' + pending.id
  expect(await call('PUT', chatPath + '/pins/' + msg.id, owner), 204, 'Pin')
  expect(await call('PUT', messages + '/' + msg.id + '/reactions', owner, { emoji: '👍' }), 204, 'React')
  expect(await call('DELETE', messages + '/' + msg.id, owner), 404, 'Foreign deletion')
  expect(await call('DELETE', messages + '/' + reply.id, owner), 200, 'Own deletion')
  const results = expect(await call('GET', messages + '/search?q=reply-' + suffix, owner), 200, 'Deleted search')
  assert.equal(results.length, 0)
  const history = expect(await call('GET', messages, owner), 200, 'Find system message')
  const system = history.items.find(item => item.kind === 'System')
  assert.ok(system)
  expect(await call('PATCH', messages + '/' + system.id, owner, { text: 'edit' }), 404, 'System immutable')
})

console.log('PASS subset T12/T13/T14 · chat lifecycle, REST access, delivery ACK, search and deduplication')

expect(await call('GET','/dashboard/landlord', owner), 200, 'Landlord dashboard')
expect(await call('GET','/dashboard/tenant', winner), 200, 'Tenant dashboard')
expect(await call('GET','/calendar?from=' + startDate + '&to=' + endDate, winner), 200, 'Tenant calendar')
for (const [format, magic] of [['pdf', '%PDF'], ['xlsx', 'PK']]) {
  const bytes = expect(await call('GET','/reports/export?format=' + format + '&facilityId=' + f.id + '&from=' + startDate + '&to=' + endDate, owner), 200, 'Owner ' + format)
  assert.equal(new TextDecoder().decode(bytes.slice(0, magic.length)), magic)
}
expect(await call('GET','/reports/export?format=pdf', winner), 403, 'Tenant report forbidden')
console.log('PASS subset T23/T24 · dashboards, calendar, PDF and Excel signatures')

await extra('T19 rejection and direct confirmation', async () => {
  const path = '/rentals/' + secondRental.id + '/rent-charges'
  const [item] = expect(await call('GET',path,winner),200,'Charge for second rental')
  const charge = '/rent-charges/' + item.id
  expect(await call('POST',charge + '/mark-paid',winner),200,'Mark')
  assert.equal(expect(await call('POST',charge + '/reject',owner),200,'Reject').status,'Pending')
  assert.equal(expect(await call('POST',charge + '/confirm',owner),200,'Confirm directly').status,'Paid')
})
await extra('T09 empty and oversized upload', async () => {
  expect(await call('POST',sharedPath,winner,docForm('application/pdf','')),400,'Empty body')
  const large = await call('POST',sharedPath,winner,docForm('application/pdf','%PDF-1.7\n' + 'x'.repeat(11 * 1024 * 1024)))
  assert.ok([400,413].includes(large.status), 'Oversized body must be rejected')
})
await extra('T16 owner request and T17 rejection', async () => {
  const item = expect(await call('POST','/rentals/' + pending.id + '/requests',owner,
    {name:'Запрос владельца',description:'Синтетический',categoryId:1,priority:'Normal'}),201,'Owner request')
  const path = '/requests/' + item.id
  expect(await call('POST',path + '/transition',owner,{status:'Rejected',version:item.version}),400,'Rejection reason required')
  const rejected = expect(await call('POST',path + '/transition',owner,{status:'Rejected',reason:'Тестовая причина',version:item.version}),200,'Reject with reason')
  assert.equal(rejected.status,'Rejected')
  const details = expect(await call('GET',path,winner),200,'Participant history')
  assert.equal(details.history.length,2)
})

await extra('T07 forbidden third property', async () => {
  expect(await call('GET','/facilities/' + third.id,winner),404,'Third property forbidden')
})
const mimePhoto = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/lYQAAAAASUVORK5CYII=','base64')
const photoForm = () => {
  const form=new FormData()
  form.append('file',new Blob([mimePhoto],{type:'image/png'}),'fixture.png')
  return form
}
await extra('T09 facility photo and ZIP contents', async () => {
  const photo = expect(await call('POST','/facilities/' + f.id + '/photos',owner,photoForm()),201,'Upload object photo')
  assert.deepEqual(Buffer.from(expect(await call('GET',filePath(photo.id),winner),200,'Participant reads photo')),mimePhoto)
  expect(await call('GET',filePath(photo.id),loser),404,'Foreign photo blocked')
  const archive = Buffer.from(expect(await call('GET',sharedPath + '/archive',winner),200,'Shared ZIP'))
  const end=archive.lastIndexOf(Buffer.from([0x50,0x4b,0x05,0x06]))
  assert.ok(end>=0)
  assert.equal(archive.readUInt16LE(end+10),1)
  const offset=archive.readUInt32LE(end+16)
  assert.equal(archive.readUInt32LE(offset),0x02014b50)
  const name=archive.toString('utf8',offset+46,offset+46+archive.readUInt16LE(offset+28))
  assert.match(name,/synthetic\.pdf$/)
  assert.ok(!/[\\/]/.test(name) && !name.includes('..'))
})
await extra('T16 priority and photo, T17 cancellation', async () => {
  const item=expect(await call('POST','/rentals/' + pending.id + '/requests',winner,
    {name:'Тест отмены',description:'Синтетический',categoryId:1,priority:'Normal'}),201,'Create cancellable request')
  const path='/requests/' + item.id
  expect(await call('POST',path + '/transition',winner,{status:'Accepted',version:item.version}),409,'Tenant cannot accept')
  const updated=expect(await call('PATCH',path + '/priority',owner,{priority:'High',version:item.version}),200,'Set priority')
  assert.equal(updated.priority,'High')
  expect(await call('POST',path + '/photos',winner,photoForm()),201,'Add request photo')
  expect(await call('POST',path + '/comments',loser,{text:'foreign'}),404,'Foreign comment')
  assert.equal(expect(await call('POST',path + '/transition',winner,{status:'Cancelled',version:updated.version}),200,'Author cancels').status,'Cancelled')
})
await extra('T23 aggregates and calendar visibility', async () => {
  const ownerDash=expect(await call('GET','/dashboard/landlord',owner),200,'Owner dashboard fixture')
  assert.equal(ownerDash.facilities,3)
  assert.equal(ownerDash.rented,2)
  assert.equal(ownerDash.expected,47000)
  assert.equal(ownerDash.received,47000)
  const tenantDash=expect(await call('GET','/dashboard/tenant',winner),200,'Tenant dashboard fixture')
  assert.deepEqual(new Set(tenantDash.rentals.map(r=>r.id)),new Set([pending.id,secondRental.id]))
  assert.equal(tenantDash.documents,1)
  const period='/calendar?from=' + startDate + '&to=' + endDate
  const allowed=expect(await call('GET',period,owner),200,'Owner calendar')
  const visible=expect(await call('GET',period,winner),200,'Tenant calendar')
  assert.deepEqual(allowed,visible)
  assert.equal(allowed.filter(r=>r.type==='RentalStart').length,2)
  assert.deepEqual(expect(await call('GET',period,loser),200,'Unrelated calendar'),[])
})

await extra('T05 explicit revoke and expiry', async () => {
  const draft = await createRental(third)
  const revoked = await invite(draft)
  expect(await call('DELETE','/rentals/' + draft.id + '/invitations/current',owner),204,'Revoke invitation')
  expect(await call('POST','/rentals/invitations/preview',winner,{token:revoked}),404,'Revoked preview')
  const expired = await invite(draft)
  assert.match(draft.id,/^[a-f0-9-]{36}$/)
  sqlFixture(`UPDATE "Invitation" SET "ExpiresAt"=now()-interval '1 minute' WHERE "RentalId"='${draft.id}' AND "RevokedAt" IS NULL;`)
  expect(await call('POST','/rentals/invitations/accept',winner,{token:expired}),404,'Expired invitation')
  expect(await call('POST','/rentals/' + draft.id + '/cancel',owner),204,'Cancel synthetic draft')
})
await extra('T08 terms, extension and participant acceptance', async () => {
  const path = '/rentals/' + pending.id
  const prior = expect(await call('GET',path,owner),200,'Original terms')
  const createProposal = async (type, terms, version) =>
    expect(await call('POST',path + '/proposals',owner,{type,terms,version}),201,'Proposal ' + type)
  const update = await createProposal('TermsChange',{startDate,endDate,monthlyPrice:24500,paymentDay:31},prior.version)
  const accept = proposal => path + '/proposals/' + proposal.id + '/accept'
  expect(await call('POST',accept(update),loser),404,'Foreign tenant approval')
  expect(await call('POST',accept(update),winner),200,'Accept terms')
  const current = expect(await call('GET',path,owner),200,'Updated terms')
  assert.equal(current.monthlyPrice,24500)
  const prolongedEnd = day(new Date(today.getTime() + 55 * 86400_000))
  const extension = await createProposal('Extend',{startDate,endDate:prolongedEnd,monthlyPrice:24500,paymentDay:31},current.version)
  expect(await call('POST',accept(extension),winner),200,'Accept extension')
  assert.equal(expect(await call('GET',path,owner),200,'Extended end date').endDate,prolongedEnd)
  assert.equal(expect(await call('GET',path + '/rent-charges',owner),200,'Historical charge')[0].amount,23500)
})
await extra('T12 Hub denial and T13 typing/ACK', async () => {
  const { HubConnectionBuilder, LogLevel } = createRequire(new URL('../frontend/package.json',import.meta.url))('@microsoft/signalr')
  const connect = session => new HubConnectionBuilder().withUrl(origin + '/hubs/chat',{accessTokenFactory:()=>session.accessToken})
    .configureLogging(LogLevel.None).build()
  const a=connect(owner), b=connect(winner), c=connect(loser)
  try {
    await Promise.all([a.start(),b.start(),c.start()])
    await assert.rejects(() => c.invoke('JoinChat',pending.id), /Чат недоступен/)
    await Promise.all([a.invoke('JoinChat',pending.id),b.invoke('JoinChat',pending.id)])
    const typing=new Promise(resolve=>a.on('TypingChanged',resolve))
    await b.invoke('Typing',pending.id,true)
    assert.equal((await Promise.race([typing,delay(2500)])).typing,true)
    const delivered = expect(await call('POST',messages,owner,{text:'hub-ack-' + suffix,clientMessageId:randomUUID()}),201,'Message for ACK')
    await b.invoke('Delivered',pending.id,delivered.id)
    await b.invoke('Read',pending.id,delivered.id)
  } finally { await Promise.allSettled([a.stop(),b.stop(),c.stop()]) }
})

await extra('T08 scheduler, termination and T18 completed charges', async () => {
  const startsTomorrow=day(new Date(today.getTime()+86400000))
  const scheduled=expect(await call('POST','/facilities/' + third.id + '/rentals',owner,
    {startDate:startsTomorrow,endDate,monthlyPrice:25000,paymentDay:31}),201,'Future rental')
  const token=await invite(scheduled)
  assert.equal(expect(await call('POST','/rentals/invitations/accept',winner,{token}),200,'Scheduled acceptance').status,'Scheduled')
  assert.match(scheduled.id,/^[a-f0-9-]{36}$/)
  sqlFixture(`UPDATE "Rental" SET "StartDate"='${startDate}' WHERE "Id"='${scheduled.id}' AND "Status"='Scheduled';`)
  const path='/rentals/' + scheduled.id
  async function awaitState(state) {
    for(let i=0;i<26;i++) {
      const current=expect(await call('GET',path,owner),200,'Scheduled fixture')
      if(current.status===state) return current
      await delay(1500)
    }
    assert.fail('Worker did not reach ' + state)
  }
  await awaitState('Active')
  const charges=expect(await call('GET',path + '/rent-charges',owner),200,'Charge at automatic activation')
  assert.equal(charges.length,1)
  sqlFixture(`UPDATE "Rental" SET "StartDate"='${startDate}'::date-2,"EndDate"='${startDate}'::date-1 WHERE "Id"='${scheduled.id}' AND "Status"='Active';`)
  await awaitState('Completed')
  const after=expect(await call('GET',path + '/rent-charges',owner),200,'Completed charges')
  assert.deepEqual(after,charges)
  const another='/rentals/' + secondRental.id
  const current=expect(await call('GET',another,winner),200,'Rental for termination')
  const proposal=expect(await call('POST',another + '/proposals',winner,{type:'TerminateRequest',version:current.version}),201,'Request termination')
  expect(await call('POST',another + '/proposals/' + proposal.id + '/accept',owner),200,'Accept termination')
  assert.equal(expect(await call('GET',another,owner),200,'Termination state').status,'Completed')
})

expect(await call('POST','/rentals/' + pending.id + '/complete', owner), 204, 'Complete tenancy')
expect(await call('GET', messages, winner), 200, 'Archived chat read')
expect(await call('POST', messages, winner, { ...text, clientMessageId: randomUUID() }), 403, 'Archived chat write')
const newRental = await createRental(f)
const newInvite = await invite(newRental)
expect(await call('POST','/rentals/invitations/accept', loser, { token: newInvite }), 200, 'New tenancy after close')
expect(await call('GET', filePath(shared.id), loser), 404, 'New tenant cannot read old file by ID')
expect(await call('GET', sharedPath + '/archive', loser), 404, 'New tenant cannot read old ZIP')
expect(await call('GET', filePath(shared.id), winner), 200, 'Former tenant retains own document')
expect(await call('GET', '/facilities/' + f.id, winner), 404, 'Former tenant cannot read current facility')
expect(await call('GET', '/rentals/' + pending.id, winner), 200, 'Former tenant retains own rental')
console.log('PASS T10/T15 · former renter isolation, read-only archive and second tenancy')
console.log('API smoke completed')


await extra('T15 archive mutations', async () => {
  expect(await call('PATCH', messages + '/' + msg.id, winner, { text: 'changed' }), 404, 'Archived edit')
  expect(await call('PUT', messages + '/' + msg.id + '/reactions', winner, { emoji: '👍' }), 404, 'Archived reaction')
  expect(await call('GET', messages, loser), 404, 'New tenant archive access')
})
await extra('T10 foreign owner', async () => {
  const stranger = await register('Landlord', 'Stranger')
  expect(await call('GET', filePath(shared.id), stranger), 404, 'Foreign owner download')
  expect(await call('GET', sharedPath + '/archive', stranger), 404, 'Foreign owner ZIP')
})
await extra('T04 archive, restore, delete, types', async () => {
  const item = await create('Archive ' + suffix)
  expect(await call('POST','/subscriptions/test-payment',owner,{facilityIds:[item.id],idempotencyKey:randomUUID()}),200,'Pay before archive')
  assert.ok(expect(await call('GET', '/facilities/types', owner), 200, 'Types').length >= 1)
  expect(await call('POST', '/facilities/' + item.id + '/archive', owner), 204, 'Archive')
  assert.equal(expect(await call('GET', '/facilities/' + item.id, owner), 200, 'Archived property').status, 'Archived')
  expect(await call('POST', '/facilities/' + item.id + '/restore', owner), 204, 'Restore paid')
  expect(await call('DELETE', '/facilities/' + item.id, owner), 204, 'Delete never rented')
})
await extra('T02 logout and T03 account changes', async () => {
  const fixture = await register('Tenant','Profile')
  const email = 'changed-' + suffix + '@example.test'
  const changedPassword = 'Synthetic-new-7654!'
  expect(await call('POST','/users/me/change-password', fixture,{currentPassword:'Incorrect-test!',newPassword:changedPassword}),401,'Incorrect current password')
  const changed = expect(await call('POST','/users/me/change-email',fixture,{currentPassword:password,newEmail:email}),200,'Email change')
  expect(await call('GET','/users/me',fixture),401,'Email change revokes old access')
  const rotated = expect(await call('POST','/users/me/change-password',changed,{currentPassword:password,newPassword:changedPassword}),200,'Password change')
  expect(await call('GET','/users/me',changed),401,'Password change revokes old access')
  expect(await call('POST','/users/auth/login',null,{email,password}),401,'Old password')
  const loggedIn = await call('POST','/users/auth/login',null,{email,password:changedPassword})
  const session = expect(loggedIn,200,'New password')
  const refreshCookie = loggedIn.headers.getSetCookie()[0].split(';')[0]
  expect(await call('POST','/users/auth/logout',session,undefined,{origin,cookie:refreshCookie}),204,'Logout')
  expect(await call('POST','/users/auth/refresh',null,undefined,{origin,cookie:refreshCookie}),401,'Logged-out refresh')
  const latest = expect(await call('POST','/users/auth/login',null,{email,password:changedPassword}),200,'Login for deletion')
  expect(await call('DELETE','/users/me',latest,{password:changedPassword}),204,'Delete account')
  expect(await call('GET','/users/me',latest),401,'Deleted account JWT')
})
await extra('T24 all-property export signatures', async () => {
  for (const [format, header] of [['pdf','%PDF'], ['xlsx','PK']]) {
    const data = expect(await call('GET','/reports/export?format=' + format,owner),200,'All-property export')
    assert.equal(new TextDecoder().decode(data.slice(0,header.length)),header)
  }
})

await extra('T04 archive preserves completed rental', async () => {
  expect(await call('POST','/facilities/' + second.id + '/archive',owner),204,'Archive previously rented facility')
  const archived=expect(await call('GET','/rentals/' + secondRental.id,winner),200,'Former tenant still sees period')
  assert.equal(archived.status,'Completed')
  expect(await call('DELETE','/facilities/' + second.id,owner),409,'Historical property cannot be deleted')
})

if (failures) process.exitCode = 1
