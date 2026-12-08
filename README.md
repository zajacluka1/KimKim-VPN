# KimKim VPN

Легковесный VPN-клиент для Windows 10/11 x64: C# / .NET 8 / WPF.
Каталог серверов получается из внешнего источника, туннель устанавливается
open-source движком, привилегированные операции выполняет SYSTEM-служба.

## Структура решения

```
VpnClient.slnx
├── src/
│   ├── VpnClient.Core/            Домен: модели, машина состояний, ошибки, интерфейсы
│   ├── VpnClient.Infrastructure/  Источник каталога, парсеры, health-checks, кэш, DPAPI, лог
│   ├── VpnClient.Vpn/             Генератор конфигов движка, адаптер, менеджер, монитор, реконнект
│   ├── VpnClient.Ipc/             Транспорт named pipes (конверты, сервер с ACL, клиент)
│   ├── VpnClient.Service/         SYSTEM-служба: хост движка + IPC
│   └── VpnClient.App/             WPF GUI: Themes/ (палитра dark/light, стили), Views/ (Home, Servers, Settings), Controls/, en/es, трей
├── tests/                         xUnit: Core / Infrastructure / Vpn (+живой sing-box) / App
├── build/publish.ps1              Полный цикл публикации (см. ниже)
├── spike/                         Материалы этапа исследования (ТЗ §21, этап 1)
├── техническое задание.md         ТЗ
├── план разработки.md             План (v1.2) и ревью
└── THIRD-PARTY-NOTICES.txt        Лицензии сторонних компонентов
```

## Сборка и запуск (разработка)

Требуется .NET 8 SDK, Windows 10/11 x64.

```
dotnet build VpnClient.slnx
dotnet test tests/VpnClient.Core.Tests
```

Запуск GUI в dev-режиме (движок в процессе GUI, без службы):

```
# бинарник движка указывается переменной окружения:
set KIMKIM_ENGINE_BIN=<путь>\sing-box.exe
dotnet run --project src/VpnClient.App
```

При запущенной службе (именованный канал `kimkim-vpn-service`) приложение
автоматически переключается на удалённое управление службой.

Запуск службы вручную (для отладки IPC): `dotnet run --project src/VpnClient.Service` — от
имени администратора (её каталоги в `C:\ProgramData\KimKimVPN` доступны только SYSTEM и
администраторам). Служба принимает команды только от процессов из каталога пакета; при
ручном запуске каталог GUI задаётся переменной `KIMKIM_IPC_ALLOWED_DIR` (без неё связка
GUI ↔ служба в дереве исходников не установится).

## Интерфейс

Окно 1100×700 (минимум 960×640, разворачивается): свой заголовок и рейл навигации
слева — Home, Servers, Settings, внизу — свернуть в трей. MVVM без внешних пакетов.

- **Home** — чип статуса и кнопка питания с кольцом: cyan→violet в покое, янтарная
  «бегущая» дуга при подключении, зелёное свечение при активном подключении, красная
  при ошибке. Справа — выбор страны (флаг, число доступных серверов), переключатель
  «Automatic» (§8.2), выбор конкретного сервера в ручном режиме и «Quick connect».
  Внизу — скорости ↓/↑ с мини-графиком, сессия, трафик, статус.
- **Servers** — поиск, сортировка (задержка / имя / последняя проверка, §8.3), список
  с индикатором задержки и панель деталей выбранного сервера (кольцо задержки,
  последняя проверка, Connect).
- **Settings** — General (язык, автозапуск, сворачивание в трей), Connection
  (автоподключение), Appearance (тёмная / светлая / системная тема), About. Изменения
  применяются по «Apply changes»; «Restore defaults» сбрасывает только черновик.

### Первый запуск и состояния каталога

Сервер считается доступным только после проверки (TCP-подключение). Проверка запускается
сразу после загрузки списка страны, первыми загружаются популярные страны (de, nl, us, gb,
fr, ch, se, jp, sg, ca) — на пустом кэше первый доступный сервер появляется через 2–5 с.

- **Первый запуск** (нет сохранённой страны): пока идут проверки — «Checking server
  availability…» и индикатор, в поле страны «Picking the best location…». Как только
  появились доступные серверы, выбирается страна с лучшей задержкой и выбор сохраняется.
- **Сохранённая страна** восстанавливается всегда и автоматически не подменяется. Если в
  ней нет серверов — «No servers in <страна> right now», где серверы есть сейчас, и кнопка
  «Choose another country».
- **Список не загрузился** (сбой сети у нескольких стран подряд и ни одного сервера) —
  «Couldn't load the server list» и «Retry». **Серверов нет нигде** — «No servers available»
  и «Retry».

Пока нет доступного сервера, кнопка Connect выключена, а подпись под ней и блок справа
объясняют причину — одного «No servers available» на все случаи больше нет.

Где что менять:

- `Themes/Dark.xaml`, `Themes/Light.xaml` — цвета тем с одинаковым набором ключей
  (`Palette.xaml` привязывает к ним кисти; смена темы перекрашивает их на месте).
- `Themes/Controls.*.xaml`, `Themes/Templates.xaml` — стили контролов и шаблоны строк.
- `Views/CatalogStatusView.xaml` — блок «проверяем / в стране нет серверов / список не
  загрузился» (общий для Home и Servers); состояние каталога — `CatalogStatus` в
  `ViewModels/MainViewModel.cs`, порядок и периоды проверки — `CatalogUpdateService`.
- `Localization/Strings.cs` — подписи en/es; в разметке — `{loc:Str Ключ}`, где
  `Ключ` — имя константы `Strings.Keys`.
- `Assets/Flags` — флаги стран (ресурсы сборки).

## Публикация

`build/publish.ps1`: проверка SDK → restore → build → все тесты →
publish App и Service (self-contained win-x64, single-file) → копирование
движка (sing-box, libcronet, wintun) → контрольные суммы SHA256SUMS.txt →
при `-Msix` — неподписанный пакет makeappx.

```
powershell -File build/publish.ps1                  # полный цикл
powershell -File build/publish.ps1 -SkipTests       # без тестов
powershell -File build/publish.ps1 -Msix            # + unsigned MSIX
powershell -File build/publish.ps1 -Msix -Sign      # + MSIX, подписанный дев-сертификатом (build/KimKimVPN-dev.msix)
powershell -File build/publish.ps1 -Store           # пакет для отправки в Microsoft Store (build/store/, без подписи)
```

`-Store`: идентичность пакета (`Package/Identity/Name`, `Publisher`, `PublisherDisplayName`)
берётся из `spike/msix/Package.appxmanifest.store.xml` — значения «App identity» из
Partner Center. Пакет не подписывается (Store подписывает сам) и не содержит `.pdb`.
Версия в этом манифесте должна быть выше предыдущего сабмишена, а `Package/Properties/DisplayName` —
совпадать с зарезервированным именем приложения («Manage app names»).

Нестандартный код выхода (≠0) при ошибке любого обязательного этапа.

## GitHub Actions — сборка пакетов

В разделе **Actions** доступны два независимых workflow:

- **Build signed VM package** — создаёт `KimKimVPN-dev.msix`, сертификат
  `KimKimVPN-dev.cer` и `INSTALL-ON-VM.txt`. Скачивайте их одним артефактом
  `kimkimvpn-dev-msix-…`; сертификат внутри артефакта соответствует именно
  этому MSIX и должен быть импортирован в хранилище **Trusted People** на VM.
- **Build Microsoft Store MSIX** — создаёт неподписанный x64-пакет в формате
  `KimKim.KimKim-VPN_<version>_x64.msix` (имя формируется из Store-манифеста). Артефакт
  `kimkimvpn-store-msix-…` содержит пакет, SHA-256 и заметки для Partner Center.
  Пакет загружается в Partner Center без подписи — Microsoft Store подписывает его
  при публикации.

Оба workflow запускаются вручную через **Actions → Run workflow**, а также
автоматически при изменениях исходников, скриптов публикации, движка или MSIX-манифестов
в pull request и при push в `main`. Тесты остаются ответственностью workflow `ci`;
сборки пакетов не повторяют их.

В репозитории хранится только публичная часть dev-сертификата. Поэтому runner создаёт
собственный временный сертификат при каждой сборке; используйте `.cer` из того же
скачанного артефакта, что и `.msix`, а не копию сертификата из исходного checkout.
Для следующей отправки в Store увеличьте `Version` в
`spike/msix/Package.appxmanifest.store.xml` и проверьте, что `DisplayName`
зарезервировано в Partner Center.

## Хранилище данных

`%LOCALAPPDATA%\KimKimVPN\` (GUI): settings.json, cache/ (каталог + ключ
источника + DPAPI-блоб конфигураций), logs/ (ротация, секреты маскируются),
runtime/ (конфиг движка; стирается при остановке).
`C:\ProgramData\KimKimVPN\` (служба): runtime движка.

## Документация

- `техническое задание.md` — полное ТЗ.
- `план разработки.md` — план и ревью.
- `spike/Форматы и совместимость.md` — результаты исследования источника
  и протоколов (этап 1), включая проверенные правила конвертации конфигов.
- `docs/Чек-лист приёмки.md` — статусы 21 критерия приёмки ТЗ.
