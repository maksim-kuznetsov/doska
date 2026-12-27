import { flushPromises } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'

import type { AdCard, PagedResult } from '../../api/client'
import { createApiClientMock } from '../../__tests__/helpers/apiClientMock'
import { mountWithRouter } from '../../__tests__/helpers/mount'

const { search } = vi.hoisted(() => ({ search: vi.fn() }))

vi.mock('../../api/client', () =>
  createApiClientMock({
    ads: { search },
    catalog: { cities: async () => [], sections: async () => [] },
  }),
)

import HomeView from '../HomeView.vue'

function mountView(path = '/') {
  return mountWithRouter({
    component: HomeView,
    routes: [
      { path: '/', name: 'home', component: HomeView },
      { path: '/ads/new', name: 'ad-new', component: { template: '<div />' } },
      { path: '/ads/:id', name: 'item-detail', component: { template: '<div />' } },
    ],
    path,
  })
}

function results(title: string): PagedResult<AdCard> {
  return {
    items: [{
      id: title,
      title,
      description: '',
      price: 100,
      cityName: 'Москва',
      categoryName: 'Велосипеды',
      sectionName: 'Транспорт',
      publishedAt: '2026-11-20T12:00:00Z',
      thumbnailUrl: null,
    }],
    totalCount: 1,
    page: 1,
    pageSize: 12,
  }
}

describe('HomeView', () => {
  beforeEach(() => {
    search.mockReset()
    search.mockResolvedValue(results('Объявление'))
  })

  it('применяет сортировку, сохраняет фильтры и возвращается на первую страницу', async () => {
    const wrapper = await mountView('/?query=велосипед&page=2')
    await flushPromises()

    await wrapper.get('.results-bar select').setValue('price_asc')
    await flushPromises()

    expect(wrapper.vm.$route.query).toEqual({ query: 'велосипед', sort: 'price_asc' })
    expect(search).toHaveBeenLastCalledWith(
      expect.objectContaining({ query: 'велосипед', sort: 'price_asc', page: 1 }),
    )
  })

  it('очищает введённый фильтр, даже если на главной его ещё не применили', async () => {
    const wrapper = await mountView()
    await flushPromises()
    const searchInput = wrapper.get<HTMLInputElement>('.filter-panel input[type="search"]')
    await searchInput.setValue('велосипед')

    const resetButton = wrapper.get('.filter-panel__actions button[type="button"]')
    await resetButton.trigger('click')
    await flushPromises()

    expect(searchInput.element.value).toBe('')
    expect(wrapper.vm.$route.fullPath).toBe('/')
  })

  it.each([false, true])('игнорирует завершение старого поиска (ошибка: %s)', async (failed) => {
    let finishFirst!: () => void
    const first = new Promise<void>((resolve) => {
      finishFirst = resolve
    })
    search.mockImplementationOnce(async () => {
      await first
      if (failed) {
        throw new Error('сбой')
      }

      return results('Первый результат')
    })
    search.mockResolvedValueOnce(results('Последний результат'))

    const wrapper = await mountView('/?query=first')
    await wrapper.vm.$router.push('/?query=latest')
    await flushPromises()
    expect(wrapper.text()).toContain('Последний результат')

    finishFirst()
    await flushPromises()

    expect(wrapper.text()).toContain('Последний результат')
    expect(wrapper.text()).not.toContain('Первый результат')
    expect(wrapper.text()).not.toContain('Не удалось загрузить объявления.')
  })
})
