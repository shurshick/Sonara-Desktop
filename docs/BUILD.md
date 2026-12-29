# Сборка Sonara Desktop на Windows

Проект использует WPF, .NET Framework 4.8, SQLite и LibVLC. Для сборки нужны .NET SDK 8, .NET Framework 4.8 Developer Pack, Windows SDK 10.0.26100.0 и Inno Setup 6.3.3. Если установлен другой Windows SDK, задайте переменную окружения SonaraSdkVersion, соответствующую каталогу UnionMetadata с Windows.winmd.

## Проверка исходников

Выполните из корня проекта в PowerShell.

```powershell
dotnet restore WebRadio.sln --locked-mode
dotnet test tests\WebRadio.Tests\WebRadio.Tests.csproj -c Release --no-restore
dotnet build WebRadio.sln -c Release -p:Platform=x64 --no-restore
```

Исполняемый файл находится в `src\WebRadio.App\bin\x64\Release\net48`. Для x86 замените значение Platform. Для тестирования на отдельной базе перед первым запуском поместите пустой файл `portable.flag` рядом с EXE в доступном для записи каталоге. Без него приложение использует профиль установленной версии. Закройте ранее запущенные копии.

## Подготовка пакетов

```powershell
.\scripts\Build-Release.ps1 -InnoCompiler "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
```

Укажите фактический путь к компилятору. Скрипт заново создаёт artifacts/release-staging, заменяет одноимённые артефакты в dist, проверяет тесты, обе архитектуры, состав файлов и распаковку Portable. Не храните пользовательские данные в этих каталогах.

В dist появятся WebRadio-Setup-x64.exe, WebRadio-Setup-x86.exe, два архива WebRadio-Portable и SHA256SUMS.txt. При публикации имена получают префикс Sonara и номер версии. Обновите имена файлов в списке контрольных сумм и проверьте хеши после загрузки.

Сохраняйте [лицензию](../LICENSE) и [уведомления о сторонних компонентах](../THIRD_PARTY.md). Перед распространением изменённой версии укажите внесённые изменения и дату.
