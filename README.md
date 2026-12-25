# FUN.PosPlugins

Плагины кассовых терминалов заведений для экосистемы FUN:

- **FUN.Pos.IikoFront** — плагин для iikoFront (iikoRMS), C# / .NET Framework 4.8, iikoFront API V8.
- **FUN.Pos.RKeeper** — ExtDLL для r_keeper 7 (интеграция через FarCards), нативный C++.
- **FUN.Pos.Shared** — общий клиент POS-API (identify / receipts / coupons / payments), без зависимостей от FUN.

## Готовые сборки

Репозиторий приватный — сборки публикуются CI в **публичный** репозиторий
[`FUN.PosPlugins.Releases`](https://github.com/koskapan/FUN.PosPlugins.Releases):

`FUN.Pos.IikoFront.zip` — сборка плагина iiko + шаблон конфига + INSTALL-IIKO.md.
`FUN.Pos.RKeeper.zip` — ExtDLL r_keeper + шаблон ExtDLL.ini + INSTALL-RKEEPER.md.

На публичной странице FUN (Материалы партнёров, AdminPanel) лежат стабильные ссылки
`releases/latest/download/...` на публичный репозиторий — фронтенд пересобирать при
обновлении плагина не нужно.

Релиз собирается CI из тега `v*` (`.github/workflows/release.yml`); вручную — кнопкой
«Run workflow» в GitHub Actions. Для публикации в публичный репозиторий используется
секрет `RELEASES_REPO_TOKEN` (fine-grained PAT с `contents: write` только на
`FUN.PosPlugins.Releases`, истекает 25.12.2027).

## Поток данных

1. Гость показывает на кассе QR «Карта заведения» из Telegram Mini App (`FUN<номер>`).
2. Плагин вызывает `POST /api/v1/pos/identify` → получает имя персонажа и балансы (показывает на экране кассы).
3. При закрытии чека плагин вызывает `POST /api/v1/pos/receipts` → FUN начисляет награды и штампы по политикам заведения.
4. QR купона погашается через `POST /api/v1/pos/coupons/inspect` + `/redeem`.
5. Оплата балансом — `POST /api/v1/pos/payments/reserve` + `/commit` (+ `/cancel`), сторно чека возвращает деньги.

Аутентификация — заголовок `X-Pos-Api-Key` (per-терминальный ключ из AdminPanel, раздел «Кассы (POS)»).

Установка: см. [docs/INSTALL-IIKO.md](docs/INSTALL-IIKO.md) и [docs/INSTALL-RKEEPER.md](docs/INSTALL-RKEEPER.md).
Актуальные копии инструкций опубликованы в публичном репозитории релизов.
