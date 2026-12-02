# Tasks

## 1. Бэкенд: список просроченных и возврат

- [x] 1.1 Добавить в `Doska.Application/Moderation/ModerationService.cs` запись `ExpiredAdItem` (Id, Title, Description, Price, CityName, CategoryName, Contacts, AuthorEmail, PublishedAt, Photos как `AdPhotoSummary`) и метод `GetExpiredAsync`, выбирающий объявления со статусом `Archived` с подключением города, категории, автора и фотографий, в порядке `PublishedAt` от новых к старым; проверка — `dotnet build` из каталога `backend` проходит
- [x] 1.2 Добавить в `ModerationService` метод возврата: загрузить объявление, отклонить его, если статус не `Archived` (через `ServiceException`), иначе вызвать доменный `Ad.Renew(now)`; проверка — `dotnet build` из каталога `backend` проходит
- [x] 1.3 Добавить в `Doska.Api/Contracts/ModerationContracts.cs` ответы `ExpiredAdResponse` (с URL фото через `MediaUrls.Photo`) и `AdReturnResponse(AdId, Status, PublishedAt)` с фабриками `From`; проверка — `dotnet build` из каталога `backend` проходит
- [x] 1.4 Добавить в `Doska.Api/Controllers/ModerationController.cs` эндпоинты `GET /api/moderation/expired` и `POST /api/moderation/ads/{id}/return` (политика `ModeratorOrAdmin` уже на контроллере); проверка — `dotnet build` и запуск API, оба эндпоинта отвечают 200 с ожидаемыми полями
- [x] 1.5 Добавить тесты в `backend/tests/Doska.Tests/ModerationApiTests.cs`: список отдаёт только архивные объявления в нужном порядке; возврат переводит объявление в «активно» с новым сроком и убирает его из списка; возврат не архивного отвечает отказом и не меняет состояние; запрос без роли модератора/администратора отвечает 403; проверка — `dotnet test` из каталога `backend` проходит

## 2. Интерфейс: страница просроченных объявлений

- [x] 2.1 Добавить в `frontend/src/api/client.ts` тип `ExpiredAdItem` и методы `api.moderation.expired()` и `api.moderation.returnAd(id)`; проверка — сборка типов не находит ошибок, `pnpm test` в `frontend` проходит
- [x] 2.2 Добавить компонент `frontend/src/components/ExpiredAdCard.vue` (заголовок, email автора, дата публикации, `AdminAdPreview`, кнопка «Вернуть» с событием `return`) и `ExpiredAdsList.vue` (пустой список через `EmptyState`); проверка — новый `frontend/src/components/__tests__/ExpiredAdCard.spec.ts` покрывает вывод данных и отправку события возврата и проходит
- [x] 2.3 Добавить представление `frontend/src/views/ExpiredAdsView.vue`: загрузка через `api.moderation.expired()`, действие возврата через `useApiAction` с перезагрузкой, сообщения об успехе и ошибке; проверка — новый `frontend/src/views/__tests__/ExpiredAdsView.spec.ts` проходит
- [x] 2.4 Добавить маршрут `/expired` (`name: 'expired-ads'`, `meta: { requiresModerator: true }`) в `frontend/src/router/index.ts` и ссылку «Просроченные» в блоке служебных разделов `frontend/src/components/UserMenu.vue` при `canModerate`; проверка — дополненный `frontend/src/router/__tests__/router.spec.ts` и тест `UserMenu` проходят через `pnpm test`

## 3. Интеграционная проверка

- [x] 3.1 Выполнить `dotnet test` из каталога `backend` и убедиться, что все тесты бэкенда проходят
- [x] 3.2 Выполнить `pnpm test` в каталоге `frontend` и убедиться, что все тесты интерфейса проходят
- [x] 3.3 Поднять `docker compose` из корня проекта и вручную проверить: модератор открывает «Просроченные», видит архивные объявления, по кнопке «Вернуть» объявление становится активным, появляется в ленте и исчезает из списка просроченных

## Workflow follow-up

- Архивировать изменение после прохождения ревью и выполнения правил проекта.
- Предложить коммит на русском языке в стиле «Архивировать change add-expired-ads-return».
