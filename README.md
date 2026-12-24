# FUN.PosPlugins

Плагины кассовых терминалов заведений для экосистемы FUN:

- **FUN.Pos.IikoFront** — плагин для iikoFront (iikoRMS), C# / .NET Framework 4.8, iikoFront API V8.
- **FUN.Pos.RKeeper** — ExtDLL для r_keeper 7 (интеграция через FarCards), нативный C++.
- **FUN.Pos.Shared** — общий клиент POS-API (identify / receipts / coupons), без зависимостей от FUN.

## Поток данных

1. Гость показывает на кассе QR «Карта заведения» из Telegram Mini App (`FUN<номер>`).
2. Плагин вызывает `POST /api/v1/pos/identify` → получает имя персонажа и балансы (показывает на экране кассы).
3. При закрытии чека плагин вызывает `POST /api/v1/pos/receipts` → FUN начисляет награды по политикам заведения.
4. QR купона погашается через `POST /api/v1/pos/coupons/inspect` + `/redeem`.

Аутентификация — заголовок `X-Pos-Api-Key` (per-терминальный ключ из AdminPanel, раздел «Кассы (POS)»).

Установка: см. [docs/INSTALL-IIKO.md](docs/INSTALL-IIKO.md) и [docs/INSTALL-RKEEPER.md](docs/INSTALL-RKEEPER.md).
