import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { setTimeout as delay } from 'node:timers/promises'

const [project, override] = process.argv.slice(2)
assert.match(project,/^kluchnik-mail-test-/)
function mailbox(path) {
  return JSON.parse(execFileSync('docker',['compose','-p',project,'-f','compose.yaml','-f',override,'exec','-T','user','curl','-fsS','http://mail:8025/api/v1' + path],{encoding:'utf8'}))
}
const email='known@example.test'
const password='Synthetic-acceptance-9123!'
const newPassword='Synthetic-replaced-9423!'
async function post(path,body) {
  const response=await fetch('http://127.0.0.1:8089/api/v1/users/auth/' + path,{method:'POST',
    headers:{'content-type':'application/json'},body:JSON.stringify(body),signal:AbortSignal.timeout(10000)})
  return {status:response.status,body:await response.text()}
}
assert.equal((await post('register',{email,password,passwordConfirmation:password,role:'Tenant',name:'Тест',surname:'Почта'})).status,200)
const miss=await post('forgot-password',{email:'unknown@example.test'})
const hit=await post('forgot-password',{email})
assert.deepEqual(hit,miss)
assert.equal(hit.status,202)
let message
for(let i=0;i<15;i++){
  const messages=mailbox('/messages').messages
  message=messages.find(item=>item.To.some(to=>to.Address===email))
  if(message){assert.equal(messages.length,1);break}
  await delay(500)
}
assert.ok(message,'Expected synthetic message in isolated Mailpit')
const stored=mailbox('/message/' + message.ID)
assert.equal(stored.From.Name,'Ключник')
assert.match(stored.HTML,/Восстановление пароля/)
assert.match(stored.HTML,/#0c2862/)
const code=stored.Text.match(/\b\d{6}\b/)?.[0]
assert.ok(code)
assert.equal((await post('reset-password',{email,code,newPassword})).status,204)
assert.equal((await post('reset-password',{email,code,newPassword})).status,400)
console.log('PASS T02: indistinguishable known/unknown HTTP response, one Mailpit envelope, sender/template, usable one-time code')

