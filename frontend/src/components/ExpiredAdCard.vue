<script setup lang="ts">
import type { ExpiredAdItem } from '../api/client'
import AdminAdPreview from './AdminAdPreview.vue'
import AppButton from './AppButton.vue'

/** Карточка просроченного объявления: данные объявления и действие возврата. */
const props = defineProps<{ item: ExpiredAdItem }>()

const emit = defineEmits<{ (event: 'return', id: string): void }>()

function formatDate(value: string): string {
  return new Date(value).toLocaleString('ru-RU')
}
</script>

<template>
  <article class="moderation-card" data-test="expired-ad">
    <div class="moderation-card__head">
      <h3 class="moderation-card__title">{{ item.title }}</h3>
      <span class="moderation-card__meta">
        {{ item.authorEmail }} · опубликовано {{ formatDate(item.publishedAt) }}
      </span>
    </div>

    <AdminAdPreview
      :photos="item.photos"
      :price="item.price"
      :city-name="item.cityName"
      :category-name="item.categoryName"
      :description="item.description"
      :contacts="item.contacts"
      status="Archived"
    />

    <div class="moderation-card__actions">
      <AppButton variant="primary" size="compact" @click="emit('return', props.item.id)">
        Вернуть
      </AppButton>
    </div>
  </article>
</template>
