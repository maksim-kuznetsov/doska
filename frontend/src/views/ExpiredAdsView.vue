<script setup lang="ts">
import { onMounted, ref } from 'vue'

import { api, type ExpiredAdItem } from '../api/client'
import { messageOf } from '../api/errors'
import AppMessage from '../components/AppMessage.vue'
import Breadcrumbs from '../components/Breadcrumbs.vue'
import ExpiredAdsList from '../components/ExpiredAdsList.vue'
import { useApiAction } from '../composables/useApiAction'

const items = ref<ExpiredAdItem[]>([])
const { error, notice, run } = useApiAction(load)
const loading = ref(false)

async function load(): Promise<void> {
  loading.value = true

  try {
    items.value = await api.moderation.expired()
  } catch (cause) {
    error.value = messageOf(cause, 'Не удалось загрузить просроченные объявления.')
  } finally {
    loading.value = false
  }
}

function returnAd(id: string): void {
  void run(
    () => api.moderation.returnAd(id),
    'Объявление возвращено в публикацию на полгода.',
    'Не удалось вернуть объявление.',
  )
}

onMounted(load)
</script>

<template>
  <section class="page">
    <Breadcrumbs :items="[{ label: 'Главная', to: '/' }]" />

    <div class="page__head">
      <h1 class="page__title">Просроченные объявления</h1>
    </div>

    <p v-if="loading" class="text-muted">Загружаем…</p>
    <AppMessage v-if="notice" variant="success">{{ notice }}</AppMessage>
    <AppMessage v-if="error" variant="error">{{ error }}</AppMessage>

    <ExpiredAdsList :items="items" @return="returnAd" />
  </section>
</template>
