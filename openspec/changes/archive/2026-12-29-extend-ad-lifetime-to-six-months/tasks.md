# Tasks

## 1. Домен и фоновая логика срока публикации

- [x] 1.1 В `backend/src/Doska.Domain/Entities/Ad.cs` заменить `public const int LifetimeDays = 7` на `public const int LifetimeMonths = 6` и обновить XML-комментарии (`LifetimeMonths`, комментарий к `PublishedAt` про «семи суток» → «полгода»). Проверка: `dotnet build Doska.sln` из каталога `backend` собирается без ошибок, ссылок на `LifetimeDays` в решении не осталось.
- [x] 1.2 В `backend/src/Doska.Application/Ads/AdService.cs` перевести `ArchiveExpiredAsync` на `now.AddMonths(-Ad.LifetimeMonths)`, а `SendExpiryRemindersAsync` — на `windowStart = now.AddMonths(-Ad.LifetimeMonths)` и `windowEnd = windowStart.AddDays(1)`. Проверка: тесты `ClassifiedAdsApiTests` и `ExpiryReminderTests` проходят после обновления данных (группы 2).
- [x] 1.3 Обновить комментарий в `backend/src/Doska.Api/Background/AdArchiveBackgroundService.cs` («старше семи дней» → «старше срока публикации»). Проверка: `dotnet build Doska.sln` без предупреждений о незавершённых комментариях.

## 2. Тесты бэкенда под новый срок

- [x] 2.1 В `backend/tests/Doska.Tests/ClassifiedAdsApiTests.cs` обновить `Archive_expired_archives_only_ads_older_than_seven_days` (переименовать в `...older_than_lifetime`, даты — относительно `Ad.LifetimeMonths`), `Auto_archive_rechecks_publication_and_rejects_stale_updates` и `Renew_republishes_archived_ad` под смещения в полгода. Проверка: `dotnet test --filter ClassifiedAdsApiTests` — зелёные.
- [x] 2.2 В `backend/tests/Doska.Tests/ExpiryReminderTests.cs` пересчитать окно напоминания от нового срока: `AddDays(-6.5)` → момент внутри последних суток от `Ad.LifetimeMonths`, `AddDays(-1)` → дата, далёкая от границы. Проверка: `dotnet test --filter ExpiryReminderTests` — зелёные.
- [x] 2.3 В `backend/tests/Doska.Tests/AdSearchApiTests.cs` обновить комментарий-ориентир (`Ad.LifetimeDays` → `Ad.LifetimeMonths`) и убедиться, что используемые даты лежат внутри нового срока. Проверка: `dotnet test --filter AdSearchApiTests` — зелёные.

## 3. Интерфейс и тексты

- [x] 3.1 В `frontend/src/views/MyAdsView.vue` и `frontend/src/views/ExpiredAdsView.vue` заменить сообщения «на 7 дней» на «на полгода». Проверка: `pnpm test` в каталоге `frontend` — `ExpiredAdsView.spec.ts` зелёный.
- [x] 3.2 В `frontend/src/views/TermsOfServiceView.vue` («публикуется на 7 дней») и `frontend/src/views/PrivacyPolicyView.vue` («через 7 дней после публикации») заменить срок на «полгода». Проверка: `pnpm test` — зелёный.
- [x] 3.3 Обновить ожидания в `frontend/src/views/__tests__/TermsOfServiceView.spec.ts` и `frontend/src/views/__tests__/PrivacyPolicyView.spec.ts` с «7 дней» на «полгода». Проверка: `pnpm test` — зелёный.

## 4. Итоговые проверки

- [x] 4.1 Полный прогон `dotnet test` из каталога `backend` — все тесты зелёные.
- [x] 4.2 Полный прогон `pnpm test` из каталога `frontend` — все тесты зелёные.
- [x] 4.3 `openspec validate "extend-ad-lifetime-to-six-months" --strict` — без ошибок.

## Workflow follow-up

- Спросить пользователя о код-ревью; при согласии выполнить `ocr review --audience agent -B openspec/changes/extend-ad-lifetime-to-six-months/proposal.md` и исправить замечания.
- Архивировать change `extend-ad-lifetime-to-six-months` (skill openspec-archive-change), чтобы дельта `classified-ads` попала в основную спецификацию.
- Сделать коммиты на русском: по изменениям кода, затем «Архивировать change extend-ad-lifetime-to-six-months».
