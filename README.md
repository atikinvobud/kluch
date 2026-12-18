# Ключник

«Ключник» помогает арендодателю и арендатору работать с объектами, срочной арендой, документами, чатом, заявками и начислениями. У каждой стороны отдельный аккаунт. Арендная плата переводится вне приложения. Оплата подписки моделируется внутри приложения.

## Локальный запуск

Понадобятся Docker Desktop с Linux Engine и Docker Compose. Для скриптов подготовки окружения нужен PowerShell 7.

```powershell
if (!(Test-Path -LiteralPath .env)) { ./infra/New-DevelopmentEnv.ps1 }
docker compose config --quiet
docker compose up -d --wait --build
```

[Вход](http://localhost:8080/login) · [Регистрация](http://localhost:8080/register)

Приложение доступно на `localhost:8080`. Шлюз раздаёт SPA и проксирует REST и SignalR. В локальной сети Compose работают PostgreSQL, MongoDB GridFS, Redis, RabbitMQ и Mailpit. Параметры SMTP и адрес интерфейса приведены в `.env.example`. Сгенерированный `.env` храните в каталоге проекта. Если локальный стек уже запускался, повторно используйте его переменные, чтобы PostgreSQL и RabbitMQ использовали пароли существующих томов.

```powershell
docker compose ps
docker compose logs --tail=80 user facility chat subscription gateway
docker compose stop
```

## Демонстрация

1. Зарегистрируйте арендодателя и арендатора в двух разных профилях браузера. Для чистого локального запуска можно использовать `landlord-demo@example.test` и `tenant-demo@example.test` с паролем `Kluchnik-demo-2026!`. Эти аккаунты создаются через форму регистрации. Сквозные тесты создают отдельные синтетические аккаунты с уникальными адресами.
2. Арендодатель добавляет объект, создаёт черновик с текущей датой начала и выпускает приглашение. Откройте ссылку в профиле арендатора и примите условия.
3. Откройте аренду с обеих сторон. После обработки события RabbitMQ появится чат. Загрузите общий PDF, создайте заявку и отметьте перевод за аренду. Подтвердите оплату в профиле арендодателя.
4. Выгрузите отчёт и завершите аренду. Проверьте архив. На странице подписки можно назначить бесплатный объект и провести тестовую оплату доступа к дополнительному объекту.

## API и архитектура

Публичный префикс REST — `/api/v1`. Документы Swagger JSON доступны через шлюз:

- [UserService](http://localhost:8080/openapi/users/v1.json)
- [FacilityService](http://localhost:8080/openapi/facilities/v1.json)
- [ChatService](http://localhost:8080/openapi/chats/v1.json)
- [SubscriptionService](http://localhost:8080/openapi/subscriptions/v1.json)

SignalR использует `/hubs/chat` и `/hubs/notifications`. Внутренние gRPC-контракты хранятся в `src/Shared/access.proto`. Источник структуры БД — миграции EF Core каждого сервиса. Сводка связей приведена в [ERD.md](ERD.md).

## Проверки

```powershell
dotnet test Kluchnik.slnx
node tests/api-smoke.mjs
node tests/load.mjs
Set-Location frontend
npm ci
npm test
npm run build
npx playwright install chromium
npm run test:e2e
```

Установленный Microsoft Edge можно использовать с `$env:PLAYWRIGHT_CHANNEL = 'msedge'`. Сквозной и нагрузочный тесты работают с уже запущенным Compose. Нагрузочный тест создаёт 50 синтетических аккаунтов и учитывает лимит регистрации. Статусы проведённых проверок приведены в [PROGRESS.md](PROGRESS.md).

### Интеграционные тесты xUnit

Запустите из корня приложения при работающем Docker Desktop.

```powershell
./tests/run-integration.ps1
```

Скрипт собирает `Kluchnik.IntegrationTests`, запускает отдельный проект Docker Compose с новыми томами и выводит результаты xUnit в консоль. Письма восстановления получает локальный Mailpit. Проверка физического удаления файла из GridFS ждёт штатный фоновый обработчик до 165 секунд. После прогона скрипт удаляет контейнеры и тома созданного им проекта.

## Резервное копирование

Для согласованного снимка остановите прикладные контейнеры, оставив хранилища доступными. Восстановление создаёт отдельный проект Compose с PostgreSQL и MongoDB и проверяет контрольные суммы файлов.

```powershell
docker compose stop gateway user facility chat subscription
./infra/Backup.ps1 -Destination .local/backup-demo
docker compose up -d --wait
./infra/Restore-Isolated.ps1 -Source .local/backup-demo -Project kluchnik-restore-demo
```

Снимок включает четыре PostgreSQL базы и базы MongoDB с вложениями. Оперативные коды Redis и очередь RabbitMQ в этот снимок не входят. Содержимое резервной копии храните вне Git.

`KLUCHNIK_TEST_DIST` позволяет Playwright читать уже собранные статические файлы из `frontend/dist`. REST и SignalR при этом продолжают идти в реальный локальный шлюз. Для проверки итогового Docker-образа запускайте Playwright без этой переменной.

