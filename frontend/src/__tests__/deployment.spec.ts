import { describe, expect, it } from 'vitest'

import { read } from './helpers/repo'

describe('Конфигурация развёртывания', () => {
  it('описывает три сервиса production-окружения', () => {
    const compose = read('docker-compose.prod.yml')

    expect(compose).toContain('postgres:')
    expect(compose).toContain('api:')
    expect(compose).toContain('web:')
    expect(compose).toContain('postgres-data:')
    expect(compose).toContain('media-data:')
    expect(compose).toContain('ConnectionStrings__Default')
  })

  it('публикует web на LAN-порт, TLS завершает общий edge', () => {
    const compose = read('docker-compose.prod.yml')
    const webBlock = / {2}web:\r?\n([\s\S]*?)\r?\nvolumes:/.exec(compose)?.[1] ?? ''

    // Локальный Caddy убран: HTTPS завершает общий edge-прокси, doska отдаёт
    // web-контейнер в LAN; к нему ходит edge.
    expect(compose).not.toContain('caddy:')
    expect(webBlock).not.toBe('')
    expect(webBlock).toContain('"8080:80"')
  })

  it('веб-сервер проксирует API и отдаёт медиа внутренним путём', () => {
    const nginx = read('deploy/nginx.conf')

    expect(nginx).toContain('try_files $uri $uri/ /index.html')
    expect(nginx).toContain('proxy_pass http://api:8080')
    expect(nginx).toContain('location /media-internal/')
    expect(nginx).toContain('internal;')
  })

  it('не хранит секреты в репозитории', () => {
    const compose = read('docker-compose.prod.yml')
    const example = read('.env.example')

    expect(compose).not.toContain('POSTGRES_PASSWORD: doska')
    expect(compose).not.toContain('Password=doska')
    expect(example).toContain('POSTGRES_PASSWORD=change-me')
  })

  it('описывает откат релиза в документации', () => {
    expect(read('deploy/DEPLOY.md')).toContain('Откат релиза')
    expect(read('README.md')).toContain('deploy/DEPLOY.md')
  })
})