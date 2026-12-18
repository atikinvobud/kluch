import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { setTimeout as delay } from 'node:timers/promises'

const origin=process.env.KLUCHNIK_URL ?? 'http://localhost:8080'
function sql(db,input){
  return execFileSync('docker',['compose','exec','-T','postgres','psql','-X','-qAt','-v','ON_ERROR_STOP=1','-U','postgres','-d',db],
    { input,encoding:'utf8' }).trim()
}
const record=sql('kluchnik_user',`SELECT "Id","Email" FROM "User" WHERE "Email" ~ '^owner-[a-f0-9-]{10}@example\\.test$' ORDER BY "CreatedAt" DESC LIMIT 1;`)
const [ownerId,email]=record.split('|')
assert.match(ownerId,/^[a-f0-9-]{36}$/)
assert.match(email,/^owner-[a-f0-9-]{10}@example\.test$/)
const active=sql('kluchnik_facility',`SELECT "Id" FROM "Rental" WHERE "OwnerId"='${ownerId}' AND "Status"='Active' LIMIT 1;`)
const archived=sql('kluchnik_facility',`SELECT "Id" FROM "Rental" WHERE "OwnerId"='${ownerId}' AND "Status"='Completed' ORDER BY "CreatedAt" DESC LIMIT 1;`)
for(const id of [active,archived]) assert.match(id,/^[a-f0-9-]{36}$/)
let token
async function api(method,path,body){
  const headers={'content-type':'application/json'}
  if (token) headers.authorization='Bearer ' + token
  return fetch(origin + '/api/v1' + path,{method,headers,body:body===undefined?undefined:JSON.stringify(body),signal:AbortSignal.timeout(10000)})
}
for(let n=0;n<3;n++){
  const result=await api('POST','/users/auth/login',{email,password:'Synthetic-demo-9123!'})
  if(result.status===429){await delay(61000);continue}
  assert.equal(result.status,200)
  token=(await result.json()).accessToken
  break
}
assert.ok(token)
const old=await api('GET','/chats/' + archived + '/messages')
assert.equal(old.status,200)
const history=await old.json()
assert.ok(history.items.length)
const path='/chats/' + active + '/messages'
const invalid=await api('POST',path,{text:'Synthetic foreign reply',replyToId:history.items[0].id,clientMessageId:randomUUID()})
assert.equal(invalid.status,404)
const sent=await api('POST',path,{text:'Synthetic edit before',clientMessageId:randomUUID()})
assert.equal(sent.status,201)
const { id }=await sent.json()
const edited=await api('PATCH',path + '/' + id,{text:'Synthetic edit after'})
assert.equal(edited.status,200)
assert.equal((await edited.json()).text,'Synthetic edit after')
console.log('PASS T14: edits own message and rejects reply to a message from another chat')

