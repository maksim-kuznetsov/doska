import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'

import type { ExpiredAdItem } from '../../api/client'
import ExpiredAdCard from '../ExpiredAdCard.vue'

const item: ExpiredAdItem = {
  id: 'ad-1',
  title: 'Велосипед',
  description: 'Аккуратный велосипед.',
  price: 25000,
  cityName: 'Москва',
  categoryName: 'Автомобили',
  contacts: '+7 900 000-00-00',
  authorEmail: 'author@example.com',
  publishedAt: '2026-11-18T10:00:00Z',
  photos: [],
}

describe('ExpiredAdCard', () => {
  it('показывает данные объявления', () => {
    const wrapper = mount(ExpiredAdCard, { props: { item } })

    expect(wrapper.find('[data-test="admin-ad-preview"]').exists()).toBe(true)
    expect(wrapper.text()).toContain('Велосипед')
    expect(wrapper.text()).toContain('author@example.com')
    expect(wrapper.text()).toContain('25000 ₽')
    expect(wrapper.text()).toContain('Москва')
    expect(wrapper.text()).toContain('Аккуратный велосипед.')
    expect(wrapper.text()).toContain('Архив')
  })

  it('отправляет событие возврата', async () => {
    const wrapper = mount(ExpiredAdCard, { props: { item } })

    const button = wrapper.findAll('button').find((candidate) => candidate.text() === 'Вернуть')
    await button!.trigger('click')

    expect(wrapper.emitted('return')?.[0]).toEqual(['ad-1'])
  })
})
