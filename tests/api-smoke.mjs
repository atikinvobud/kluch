import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'

const origin = process.env.KLUCHNIK_URL ?? 'http://localhost:8080'
const password = 'Synthetic-demo-9123!'
const suffix = randomUUID().slice(0, 10)
const call = async (method, path, session, body, extraHeaders = {}) => {
  const headers = { ...extraHeaders }
  if (session?.accessToken) headers.authorization = 'Bearer ' + session.accessToken
  if (body && !(body instanceof FormData)) headers['content-type'] = 'application/json'
  const response = await fetch(origin + '/api/v1' + path, {
    method, headers, body: body instanceof FormData || body === undefined ? body : JSON.stringify(body),
    signal: AbortSignal.timeout(10000),
  })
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
assert.deepEqual(expect(await call('POST','/subscriptions/test-payment', owner, payment), 200, 'Repeated payment').payments.map(x => x.id).sort(), receipt.payments.map(x => x.id).sort())
expect(await call('PATCH','/facilities/' + second.id, owner, { ...facilityInput, version: second.version }), 200, 'Paid access')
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

