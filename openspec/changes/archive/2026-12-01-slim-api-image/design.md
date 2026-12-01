# Design

## Context

См. `proposal.md` — «Why». Текущее состояние, определяющее подход:

- `backend/Dockerfile`: `aspnet:10.0` (Debian) как runtime, поверх `apt-get install libgssapi-krb5-2 curl`, запуск от `root`, точка входа `dotnet Doska.Api.dll`.
- `docker-compose.prod.yml`: healthcheck `api` через `curl -fsS http://localhost:8080/api/health`, том `data-protection-keys` смонтирован в `/root/.aspnet/DataProtection-Keys`.
- Решения про `curl`, GSSAPI и том ключей зафиксированы в архивных изменениях `add-vps-deploy-guide` и `harden-production-runtime`; новое изменение их пересматривает.
- Приложение: EF Core + Npgsql, MVC-контроллеры с antiforgery-фильтром, Swashbuckle только в `Development`, SkiaSharp с нативными Linux-ассетами, инвариантная культура разбора (только `CultureInfo.InvariantCulture` во всём коде).

## Goals / Non-Goals

**Goals:**
- Меньший runtime-образ API при неизменном поведении приложения и контракта Web API.
- Запуск от непривилегированного пользователя.
- Сохранение валидных healthcheck, GSSAPI и Data Protection.

**Non-Goals:**
- Native AOT и `PublishTrimmed` — см. решение ниже.
- Изменения в `frontend` (nginx) и в схеме данных.

## Decisions

### Не переходить на Native AOT (и trimming)

EF Core требует динамической генерации кода и рефлексии и не поддерживает AOT/trimming; MVC-контроллеры (`AddControllersWithViews`, antiforgery-фильтр) и Swashbuckle тоже не AOT-совместимы — AOT поддерживает только minimal API с source-generated JSON. Полноценный AOT означал бы переписывание слоя данных (на ручной ADO.NET/Dapper) и перевод всех контроллеров на minimal API — это выходит за рамки уменьшения образа.

*Альтернативы:* (1) AOT с переписыванием — отклонено как несоразмерно большой объём и риск регрессий; (2) self-contained + `runtime-deps` без AOT — оставлено как кандидат для замера (см. ниже), но без сокращения кода выигрыш меньше.

### Базовый образ выбирается по замерам

Кандидаты (все `10.0`):

| Кандидат | Плюсы | Минусы / риски |
| --- | --- | --- |
| `aspnet:10.0-alpine` | Есть busybox (`wget`, `sh`) → простой healthcheck; `apk add krb5-libs` для GSSAPI | libc musl — нужны Linux-ассеты SkiaSharp под musl |
| `aspnet:10.0-noble-chiseled` | Минимальный, non-root по умолчанию | Нет shell/`curl`/`wget` → healthcheck и GSSAPI требуют отдельных решений |
| `runtime-deps:10.0-*-chiseled` (self-contained, без AOT/trimming) | Компактнее, чем `aspnet` framework-dependent | Другая модель публикации и обновления рантайма |

Порядок: собрать кандидатов, замерить размер (`docker image inspect`), потребление памяти и время старта того же API, затем выбрать победителя по совокупности критериев (размер, простота healthcheck, наличие GSSAPI, стабильность). При прочих равных предпочтение отдаётся варианту, который сохраняет контейнерный healthcheck без добавления сторонних бинарников.

### GSSAPI без Debian apt

Библиотеку для динамической загрузки GSSAPI ставим штатным способом выбранного образа: на alpine — `apk add --no-cache krb5-libs`; на chiseled — использовать вариант `-extra` (если он содержит Kerberos-библиотеки) либо скопировать нужные `.so` из соседнего слоя. Точный способ подтверждается при замере: в журнале не должно быть ошибки загрузки GSSAPI. *Отклонение от `harden-production-runtime` фиксируется явно:* команда `apt-get` из runtime-слоя удаляется.

### Healthcheck

- На alpine: `wget -q --spider http://localhost:8080/api/health` (busybox, как у сервиса `web`).
- На chiseled: shell и HTTP-клиента нет, поэтому либо добавляется минимальный статический бинарник для healthcheck, либо (если это усложняет образ) chiseled не выбирается. Это один из критериев выбора.

### Ключи Data Protection под non-root

Путь по умолчанию (`/root/.aspnet/...`) недоступен непривилегированному пользователю. Варианты:

1. **Без правки кода:** задать `HOME` непривилегированному пользователю, создать в образе каталог `$HOME/.aspnet/DataProtection-Keys` с владельцем-приложением и смонтировать туда том `data-protection-keys`; именованный том наследует владельца из образа.
2. **С настройкой:** добавить в `Program.cs` чтение `DataProtection:KeysPath` и `PersistKeysToFileSystem`, смонтировать том в заданный путь.

Выбирается вариант 1 — он сохраняет поведение и не трогает код приложения. В `docker-compose.prod.yml` путь монтирования тома меняется на новый.

## Risks / Trade-offs

- [SkiaSharp не работает на musl (alpine)] → есть пакет `SkiaSharp.NativeAssets.Linux.NoDependencies`; при замере проверяется обработка фотографии; при провале — chiseled (glibc).
- [chiseled не имеет shell → healthcheck и отладка усложняются] → критерий выбора; при выборе chiseled добавляется минимальный healthcheck-механизм.
- [GSSAPI-библиотека отсутствует в выбранном образе] → проверяется лог подключения к PostgreSQL; при необходимости образ `-extra` или `apk add krb5-libs`.
- [Инвариантная глобализация ломает форматы] → сейчас код использует только `InvariantCulture`; при включении `InvariantGlobalization` прогоняются тесты, включая `RequestCultureTests`.
- [Смена пути ключей Data Protection разлогинит текущие сессии при первом деплое] → приемлемо для релиза; том сохраняется, последующие перезапуски стабильны.
- [Медиа-том `/var/www/media` и outbox должны остаться доступны на запись] → права проверяются при замере; при non-root каталоги создаются с нужным владельцем.

## Migration Plan

1. Собрать кандидатов и замерить; зафиксировать выбранный образ в `backend/Dockerfile`.
2. Обновить `docker-compose.prod.yml`: healthcheck `api` и путь тома ключей.
3. Обновить `deploy/DEPLOY.md` и `README.md` (сборка, проверка, диагностика).
4. Откат: вернуть предыдущую ревизию `backend/Dockerfile` и `docker-compose.prod.yml` и пересобрать; тома (медиа, ключи, БД) сохраняются.

## Результаты замеров (spike)

Собраны из текущего кода (несжатый размер, `docker image inspect .Size`):

| Вариант | База | Publish | Размер |
| --- | --- | --- | --- |
| Текущий production | `aspnet:10.0` (Debian) + `apt` | по умолчанию | 473.5 МБ |
| A. alpine + RID | `aspnet:10.0-alpine` + `krb5-libs` | `-r linux-musl-x64` | **211.7 МБ** |
| B. chiseled-extra + RID | `aspnet:10.0-noble-chiseled-extra` | `-r linux-x64` | 265.7 МБ |
| C. self-contained alpine | `runtime-deps:10.0-alpine` + `krb5-libs` | `-r linux-musl-x64 --self-contained` | 210.1 МБ |
| D. self-contained chiseled | `runtime-deps:10.0-noble-chiseled` | `-r linux-x64 --self-contained` | 207.3 МБ |

Промежуточно установлено: без указания RID публикация копирует нативные ассеты SkiaSharp для всех платформ (`/app/runtimes` = 70.8 МБ); `-r` оставляет только нужный RID (8–11 МБ).

**Выбор: вариант A** — `aspnet:10.0-alpine`, framework-dependent, publish `-r linux-musl-x64`, `apk add krb5-libs`. Итог: 473.5 МБ → 211.7 МБ (примерно −55%).

Почему не остальные:
- C и D дают ~2–4 МБ выигрыша (в пределах шума), но self-contained усложняет модель публикации, а chiseled-lite без shell ломает healthcheck.
- B (chiseled-extra) крупнее alpine и тоже без shell/wget.

Проверено на варианте A: сквозной `scripts/smoke.ps1` пройден целиком (здоровье → регистрация → подтверждение → загрузка фото (SkiaSharp на musl) → модерация → лента → «Продано» → очистка); ошибок загрузки GSSAPI в журнале нет; старт ~1.6 с; память в покое ~92 МиБ.

## Open Questions

Нет.
