import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'

import { createApiClientMock } from '../../__tests__/helpers/apiClientMock'

const { list, read } = vi.hoisted(() => ({ list: vi.fn(), read: vi.fn() }))

vi.mock('../../api/client', () =>
  createApiClientMock({
    adminOutbox: {
      list: () => list(),
      read: (fileName: string) => read(fileName),
    },
  }),
)

import router from '../../router'
import AdminOutboxView from '../AdminOutboxView.vue'

function mountView() {
  return mount(AdminOutboxView, { global: { plugins: [router] } })
}

describe('AdminOutboxView', () => {
  beforeEach(() => {
    list.mockReset()
    read.mockReset()
  })

  it('показывает письма с получателем и темой', async () => {
    list.mockResolvedValue([
      {
        fileName: 'mail.eml',
        size: 100,
        modifiedAt: '2026-11-20T12:00:00Z',
        recipient: 'user@example.com',
        subject: 'Подтверждение email',
        sentAt: '2026-11-20T12:00:00Z',
      },
    ])

    const wrapper = mountView()
    await flushPromises()

    expect(wrapper.findAll('[data-test="outbox-message"]')).toHaveLength(1)
    expect(wrapper.text()).toContain('Подтверждение email')
    expect(wrapper.text()).toContain('user@example.com')
    expect(wrapper.find('.breadcrumbs').text()).toContain('Главная')
    expect(wrapper.find('.breadcrumbs').text()).not.toContain('Письма (outbox)')
  })

  it('открывает выбранное письмо', async () => {
    list.mockResolvedValue([
      {
        fileName: 'mail.eml',
        size: 100,
        modifiedAt: '2026-11-20T12:00:00Z',
        recipient: 'user@example.com',
        subject: 'Подтверждение email',
        sentAt: '2026-11-20T12:00:00Z',
      },
    ])
    read.mockResolvedValue({ content: 'To: user@example.com\n\ntoken=abc' })

    const wrapper = mountView()
    await flushPromises()

    await wrapper.find('[data-test="outbox-message"] button').trigger('click')
    await flushPromises()

    expect(read).toHaveBeenCalledWith('mail.eml')
    expect(wrapper.find('[data-test="outbox-content"]').text()).toContain('token=abc')
  })

  it.each([false, true])('сохраняет выбранное письмо после предыдущего запроса (ошибка: %s)', async (failed) => {
    list.mockResolvedValue(['first', 'second'].map((name) => ({
      fileName: `${name}.eml`,
      size: 100,
      modifiedAt: '2026-11-20T12:00:00Z',
      recipient: `${name}@example.com`,
      subject: name,
      sentAt: null,
    })))
    let finishFirst!: () => void
    const first = new Promise<void>((resolve) => {
      finishFirst = resolve
    })
    read.mockImplementationOnce(async () => {
      await first
      if (failed) {
        throw new Error('сбой')
      }

      return { content: 'Текст первого письма' }
    })
    read.mockResolvedValueOnce({ content: 'Текст второго письма' })

    const wrapper = mountView()
    await flushPromises()

    const [firstButton, secondButton] = wrapper.findAll('[data-test="outbox-message"] button')
    await firstButton!.trigger('click')
    await secondButton!.trigger('click')
    await flushPromises()
    finishFirst()
    await flushPromises()

    const preview = wrapper.get('[data-test="outbox-content"]')
    expect(preview.text()).toContain('second@example.com')
    expect(preview.get('pre').text()).toBe('Текст второго письма')
    expect(wrapper.text()).not.toContain('Не удалось прочитать письмо.')
  })

  it('сообщает о пустом ящике', async () => {
    list.mockResolvedValue([])

    const wrapper = mountView()
    await flushPromises()

    expect(wrapper.text()).toContain('Писем нет')
  })

  it('показывает ошибку загрузки', async () => {
    list.mockRejectedValue(new Error('сбой'))

    const wrapper = mountView()
    await flushPromises()

    expect(wrapper.text()).toContain('Не удалось загрузить письма.')
  })
})
