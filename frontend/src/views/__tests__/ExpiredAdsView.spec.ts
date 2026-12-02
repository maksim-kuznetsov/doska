import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'

import { createApiClientMock } from '../../__tests__/helpers/apiClientMock'

const { expired, returnAd } = vi.hoisted(() => ({ expired: vi.fn(), returnAd: vi.fn() }))

vi.mock('../../api/client', () =>
  createApiClientMock({
    moderation: {
      expired: () => expired(),
      returnAd: (id: string) => returnAd(id),
    },
  }),
)

import router from '../../router'
import ExpiredAdsView from '../ExpiredAdsView.vue'

function mountView() {
  return mount(ExpiredAdsView, { global: { plugins: [router] } })
}

const item = {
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

describe('ExpiredAdsView', () => {
  beforeEach(() => {
    expired.mockReset()
    returnAd.mockReset()
  })

  it('показывает просроченные объявления', async () => {
    expired.mockResolvedValue([item])

    const wrapper = mountView()
    await flushPromises()

    expect(wrapper.findAll('[data-test="expired-ad"]')).toHaveLength(1)
    expect(wrapper.text()).toContain('Велосипед')
    expect(wrapper.text()).toContain('author@example.com')
  })

  it('сообщает об отсутствии просроченных объявлений', async () => {
    expired.mockResolvedValue([])

    const wrapper = mountView()
    await flushPromises()

    expect(wrapper.text()).toContain('Просроченных объявлений нет')
  })

  it('возвращает объявление и перечитывает список', async () => {
    expired.mockResolvedValue([item])
    returnAd.mockResolvedValue({ adId: 'ad-1', status: 'Active', publishedAt: '2026-12-01T00:00:00Z' })

    const wrapper = mountView()
    await flushPromises()

    const button = wrapper.findAll('button').find((candidate) => candidate.text() === 'Вернуть')
    await button!.trigger('click')
    await flushPromises()

    expect(returnAd).toHaveBeenCalledWith('ad-1')
    expect(wrapper.text()).toContain('Объявление возвращено в публикацию')
    expect(expired).toHaveBeenCalledTimes(2)
  })

  it('показывает ошибку загрузки', async () => {
    expired.mockRejectedValue(new Error('сбой'))

    const wrapper = mountView()
    await flushPromises()

    expect(wrapper.text()).toContain('Не удалось загрузить просроченные объявления.')
  })
})
