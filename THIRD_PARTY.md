# Сторонние компоненты и данные

Ограничение коммерческого использования Sonara Desktop не изменяет права по лицензиям перечисленных компонентов. Сторонние знаки и логотипы принадлежат соответствующим правообладателям.

| Компонент | Условия и исходники |
|---|---|
| LibVLCSharp 3.10.1 | VideoLAN и участники. [Исходники](https://code.videolan.org/videolan/LibVLCSharp/-/tree/3.10.1), [пакет](https://www.nuget.org/packages/LibVLCSharp/3.10.1), LGPL-2.1-or-later |
| VideoLAN.LibVLC.Windows 3.0.23.1 | VideoLAN и участники. [Пакет](https://www.nuget.org/packages/VideoLAN.LibVLC.Windows/3.0.23.1), [исходники VLC](https://download.videolan.org/pub/videolan/vlc/3.0.23/), [сборка для Windows](https://code.videolan.org/videolan/vlc/-/tree/3.0.x/extras/package/win32), LGPL-2.1-or-later по описанию пакета. Входящие модули и кодеки сохраняют собственные условия |
| Newtonsoft.Json 13.0.3 | James Newton-King и участники. [MIT](licenses/Newtonsoft-MIT.txt), [исходники](https://github.com/JamesNK/Newtonsoft.Json/tree/13.0.3) |
| Microsoft.Extensions и зависимости .NET | .NET Foundation и участники. [MIT](licenses/dotnet-MIT.txt), [исходники](https://github.com/dotnet/runtime) |
| System.Data.SQLite.Core 1.0.119 и SQLite | [Пакет](https://www.nuget.org/packages/System.Data.SQLite.Core/1.0.119), [System.Data.SQLite](https://system.data.sqlite.org/), [условия SQLite](https://sqlite.org/copyright.html) |

Sonara использует динамически подключаемые библиотеки VideoLAN без изменения их кода. Их можно заменить совместимыми версиями той же архитектуры. Разрешена обратная разработка для отладки изменений библиотек. Текст [GNU LGPL 2.1](licenses/LGPL-2.1.txt) прилагается. Перечень зафиксированных зависимостей приведён в packages.lock.json соответствующих проектов.

.NET Framework устанавливается отдельно. Для сборки установщика применяется [Inno Setup](https://jrsoftware.org/isinfo.php). Эти продукты регулируются собственными условиями.

Источники каталога — [Radio Browser](https://www.radio-browser.info/) и [WebRadio](https://github.com/shurshick/WebRadio/tree/catalog). Данные могут устаревать. [Источники логотипов](assets/station-logos/README.md) перечислены отдельно. Вещатели не являются спонсорами проекта. Аудиозаписи в состав программы не входят.
