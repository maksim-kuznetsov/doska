<script setup lang="ts">
import type { ExpiredAdItem } from '../api/client'
import EmptyState from './EmptyState.vue'
import ExpiredAdCard from './ExpiredAdCard.vue'

/** Список просроченных объявлений: показывает карточки и отправляет возврат родителю. */
defineProps<{ items: ExpiredAdItem[] }>()

const emit = defineEmits<{ (event: 'return', id: string): void }>()
</script>

<template>
  <EmptyState
    v-if="items.length === 0"
    title="Просроченных объявлений нет"
    description="Объявления с истёкшим сроком публикации появятся здесь."
  />

  <div v-else class="moderation-list">
    <ExpiredAdCard
      v-for="item in items"
      :key="item.id"
      :item="item"
      @return="emit('return', $event)"
    />
  </div>
</template>
