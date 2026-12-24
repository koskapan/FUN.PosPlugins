# Установка плагина FUN.Pos.IikoFront (iikoFront)

## Требования

- iikoRMS с iikoFront на Windows (плагин: .NET Framework 4.8).
- Исходящий HTTPS (443) с кассового терминала до FUN Gateway.
- API-ключ терминала: AdminPanel → заведение → «Кассы (POS)» → создать ключ
  (код терминала, например `IKKO-01`).

## Сборка

Версия SDK `Resto.Front.Api.V8` в `FUN.Pos.IikoFront.csproj` должна соответствовать
версии iikoRMS на кассе. Список версий: https://www.nuget.org/packages/Resto.Front.Api.V8.
Если iikoRMS другой версии — обновите PackageReference под сборку клиента
(проверяется по версии `Resto.Front.Api.dll` в каталоге `iikoRMS\Front.Net`).

```powershell
dotnet build -c Release src\FUN.Pos.IikoFront\FUN.Pos.IikoFront.csproj
```

## Установка на кассу

1. Закройте iikoFront.
2. Скопируйте в `C:\Program Files\iiko\iikoRMS\Front.Net\Plugins\FUN.Pos.IikoFront\`:
   - `FUN.Pos.IikoFront.dll`
   - `FUN.Pos.Shared.dll`
   - `System.Text.Json.dll` и прочие зависимости из папки сборки (`CopyLocalLockFileAssemblies` уже выставлен)
   - `FUN.Pos.IikoFront.dll.config` (заполните `BaseUrl`, `ApiKey`, `TerminalCode`).
3. Запустите iikoFront.

## Работа кассира

- **«FUN карта»** на экране заказа → скан QR карты заведения из Mini App гостя
  (или ручной ввод 13-значного номера) → на экране имя персонажа и балансы.
- **«FUN купон»** в меню плагинов → скан QR купона → погашение.
- Закрытие чека ничем не отличается от обычного: плагин сам отправляет чек в FUN,
  награды начисляются по политикам заведения, а штамп-карты (включая бессрочные
  циклические, например «6 чеков — кофе») копят штампы. Если интернет пропал — чек попадает
  в очередь (`%ProgramData%\FUN.Pos.IikoFront\outbox`) и уйдёт при восстановлении связи.
- Награда заполненной штамп-карты-купон гасится на кассе кнопкой «FUN купон»
  (скан QR купона из Mini App гостя).

## Ограничения фазы 1

- Оплата бонусами/балансом с кассы не поддерживается (только начисление).
- Отмена (сторно) чека в iiko фиксируется в FUN, но выданные награды не отзываются
  автоматически — сверка через журнал в AdminPanel.
