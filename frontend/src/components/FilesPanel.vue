<script setup lang="ts">
import { Download, FileText, Trash2 } from 'lucide-vue-next'
import { onMounted, ref } from 'vue'
import { api, download, upload } from '../http'
import { label } from '../format'
import { useTask } from '../task'
import type { Attachment } from '../types'
import ImagePreview from './ImagePreview.vue'
import Feedback from './Feedback.vue'

const props = defineProps<{ endpoint: string; writable: boolean; removable?: boolean; photo?: boolean }>()
const files = ref<Attachment[]>([])
const selected = ref<File | null>(null)
const fileInput = ref<HTMLInputElement>()
const category = ref('Contract')
const { busy, error, notice, run } = useTask()
const categories = ['Contract', 'Act', 'Receipt', 'Addendum', 'Other']

async function load() { files.value = (await api.get<Attachment[]>(props.endpoint)).data }
onMounted(() => { void run(load) })

function select(event: Event) { selected.value = (event.target as HTMLInputElement).files?.[0] ?? null }
async function send() {
  const file = selected.value
  if (!file) return
  await run(async () => {
    await upload(props.endpoint, file, props.photo ? undefined : category.value)
    selected.value = null
    if (fileInput.value) fileInput.value.value = ''
    await load()
  }, 'Файл загружен.')
}
async function remove(file: Attachment) {
  if (!window.confirm('Удалить «' + file.originalFileName + '»?')) return
  await run(async () => {
    await api.delete(props.photo ? props.endpoint + '/' + file.id : '/documents/' + file.id)
    await load()
  })
}
</script>

<template>
  <div class="stack">
    <div v-if="!photo && files.length" class="actions">
      <button class="button" type="button" :disabled="busy" @click="run(() => download(endpoint + '/archive', 'documents.zip'))"><Download :size="16" /> Скачать ZIP</button>
    </div>
    <p v-if="!files.length && !busy" class="subtle">{{ photo ? 'Фотографий пока нет.' : 'Документов пока нет.' }}</p>
    <ul class="rows">
      <li v-for="file in files" :key="file.id" class="row">
        <span><ImagePreview v-if="photo" :path="'/documents/' + file.id + '/download'" :alt="file.originalFileName" class="mb-2 max-h-40 max-w-full" /><strong><FileText class="inline" :size="17" /> {{ file.originalFileName }}</strong><br /><span class="subtle">{{ file.category ? label(file.category) + ' · ' : '' }}{{ Math.ceil(file.size / 1024) }} КБ</span></span>
        <div class="actions">
          <button class="icon-button" type="button" :aria-label="'Скачать ' + file.originalFileName" :disabled="busy"
            @click="run(() => download('/documents/' + file.id + '/download', file.originalFileName))"><Download :size="17" /></button>
          <button v-if="writable && removable" class="icon-button danger" type="button" :aria-label="'Удалить ' + file.originalFileName"
            :disabled="busy" @click="remove(file)"><Trash2 :size="17" /></button>
        </div>
      </li>
    </ul>
    <form v-if="writable" class="filter" @submit.prevent="send">
      <label v-if="!photo">Категория<select v-model="category"><option v-for="key in categories" :key="key" :value="key">{{ label(key) }}</option></select></label>
      <label>{{ photo ? 'Фотография' : 'Документ' }}<input ref="fileInput" type="file" :accept="photo ? '.jpg,.jpeg,.png' : '.pdf,.docx,.jpg,.jpeg,.png'" required @change="select" /></label>
      <button class="button primary" :disabled="busy || !selected">Загрузить</button>
    </form>
    <Feedback :busy="busy" :error="error" :notice="notice" />
  </div>
</template>

