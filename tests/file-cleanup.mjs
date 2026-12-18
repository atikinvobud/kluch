import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { execFileSync } from 'node:child_process'
import { setTimeout as delay } from 'node:timers/promises'

const suffix = randomUUID().replaceAll('-', '')
const filename = 'cleanup-' + suffix + '.pdf'
const trigger = 'test_cleanup_' + suffix
const origin = process.env.KLUCHNIK_URL ?? 'http://localhost:8080'
let token
async function api(method, path, body) {
  const headers = token ? { authorization: 'Bearer ' + token } : {}
  if (body && !(body instanceof FormData)) headers['content-type'] = 'application/json'
  return fetch(origin + '/api/v1' + path, { method, headers,
    body: body instanceof FormData || body === undefined ? body : JSON.stringify(body), signal: AbortSignal.timeout(10000) })
}
function sql(input) {
  return execFileSync('docker', ['compose','exec','-T','postgres','psql','-X','-qAt','-v','ON_ERROR_STOP=1','-U','postgres','-d','kluchnik_facility'],
    { input, encoding: 'utf8', timeout: 10000 }).trim()
}
function grid(query) {
  return execFileSync('docker', ['compose','exec','-T','mongo','mongosh','--quiet','--eval',query], { encoding: 'utf8', timeout: 10000 }).trim()
}
const password = 'Synthetic-demo-9123!'
let account
for (let attempt = 0; attempt < 4; attempt++) {
  account = await api('POST','/users/auth/register',{ role:'Landlord', email:'cleanup-' + suffix + '@example.test',
    password, passwordConfirmation:password, name:'Тест',surname:'Очистка' })
  if (account.status !== 429) break
  await delay(61000)
}
assert.equal(account.status, 200)
token = (await account.json()).accessToken
const response = await api('POST','/facilities',{ name:'Cleanup fixture ' + suffix, typeId:1, price:25000,
  address:{ town:'Казань',street:'Учебная',houseNumber:'12' } })
assert.equal(response.status,201)
const { id } = await response.json()
const route = '/facilities/' + id + '/documents'
sql(`BEGIN;
CREATE FUNCTION ${trigger}() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
  IF NEW."OriginalFileName" = '${filename}' THEN RAISE EXCEPTION 'synthetic cleanup test'; END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER ${trigger} BEFORE INSERT ON "Application" FOR EACH ROW EXECUTE FUNCTION ${trigger}();
COMMIT;`)
try {
  const form = new FormData()
  form.append('file', new Blob(['%PDF-1.7\nSynthetic cleanup fixture'], { type:'application/pdf' }), filename)
  form.append('category','Contract')
  assert.equal((await api('POST',route,form)).status,500)
  const list = await api('GET',route)
  assert.equal(list.status,200)
  assert.equal((await list.json()).length,0)
  const lookup = 'const store=db.getSiblingDB("kluchnik_facility");'
  const document = grid(lookup + 'print(store.fs.files.findOne({filename:' + JSON.stringify(filename) + '})._id.toHexString())')
  assert.match(document, /^[a-f0-9]{24}$/)
  assert.equal(sql(`SELECT count(*) FROM "FileCleanup" WHERE "DocumentId"='${document}';`),'1')
  sql(`UPDATE "FileCleanup" SET "NextAttemptAt"=now() WHERE "DocumentId"='${document}';`)
  for (let attempt=0; attempt<22; attempt++) {
    if (sql(`SELECT count(*) FROM "FileCleanup" WHERE "DocumentId"='${document}';`) === '0') break
    await delay(2000)
  }
  assert.equal(sql(`SELECT count(*) FROM "FileCleanup" WHERE "DocumentId"='${document}';`),'0')
  assert.equal(grid(lookup + 'const id=ObjectId("' + document + '"); print(store.fs.files.countDocuments({_id:id})+store.fs.chunks.countDocuments({files_id:id}));'),'0')
  console.log('PASS T11 · SQL rolled back, cleanup persisted and GridFS file/chunks removed')
} finally {
  sql(`BEGIN; DROP TRIGGER ${trigger} ON "Application"; DROP FUNCTION ${trigger}(); COMMIT;`)
}

