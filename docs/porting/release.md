# Сборка, установка и выпуск

Laywerty устанавливается для текущего пользователя в `%LOCALAPPDATA%\Programs\Laywerty`. Пользовательские данные хранятся отдельно в `%LOCALAPPDATA%\osoTEC\Laywerty`; штатное удаление MSI сохраняет их. Требуется Windows 11 x64 24H2 или новее.

## Сборка из исходников

Установите .NET SDK, указанный в `global.json`, и PowerShell 7.4+. Исходные словари находятся в `Resources/Dictionaries/base/` и изменяются вместе с кодом. Обычная сборка автоматически создаёт пакет из них. Для запуска из Visual Studio или командной строки:

```powershell
dotnet run --project src/Laywerty
```

Для проверки приложения и его актуального словарного пакета:

```powershell
dotnet test Laywerty.slnx -c Release
```

Исторические корпусные проверки, требующие точного исходного набора Qwerty Switcher, запускаются отдельно с `LAYWERTY_DICTIONARY_DIRECTORY`, указывающим на неизменённую копию исходных словарей и созданный из неё `base.lwdpack`. Они не ограничивают развитие текущих словарей.

## Локальный MSI

Для тестовой сборки с локальными словарями (без встроенного доверия к обновлениям):

```powershell
$output = Join-Path $env:TEMP "Laywerty-$(New-Guid)"
& ./tools/release/Build-Msi.ps1 -Version 0.12.18 -OutputDirectory $output -Unsigned
```

Папка вывода должна быть новой. Для проверки используйте чистую виртуальную машину Windows 11. Проверьте обычную и тихую (`msiexec /i <файл.msi> /qn /norestart`) установку, обновление и удаление.

## GitHub Releases

Workflow `CI` запускает тесты и проверяет сборку MSI со словарями из репозитория. Workflow `Release` запускается вручную для существующего тега `vX.Y.Z` и использует защищённое окружение `release`.

Перед выпуском необходимо подтвердить права на словари и настроить окружение:

- `LAYWERTY_DICTIONARIES_APPROVED=true` — только после подтверждения прав на распространение базовых словарей;
- `LAYWERTY_RELEASE_KEY_ID` — идентификатор ключа (переменная);
- `LAYWERTY_RELEASE_PUBLIC_KEY` — публичный P-256 SPKI в Base64 (секрет окружения);
- `LAYWERTY_RELEASE_PRIVATE_KEY` — закрытый P-256 PEM (секрет окружения).

Включите обязательное подтверждение окружения владельцем и неизменяемость выпусков в настройках GitHub. Закрытый ключ не должен храниться в репозитории. Подпись относится к манифесту обновления; подпись Windows Authenticode для MSI настраивается отдельно.

Workflow выполняет тесты, генерирует словарный пакет из исходников тега с контрольными суммами каждого файла, собирает MSI и публикует `Laywerty-X.Y.Z.msi` и `Laywerty-update.json`. Используемый приложением адрес манифеста — `https://github.com/skodapilot/Laywerty/releases/latest/download/Laywerty-update.json`. Приложение проверяет подпись, версию, срок действия и контрольную сумму MSI; установка требует явного согласия пользователя. Не заменяйте файлы уже опубликованной версии. Подписанный манифест действителен 366 дней; публикуйте следующую версию до истечения срока. Смена ключа без переходного выпуска требует ручной установки версии с новым доверенным ключом.

Для GitHub Pages в настройках репозитория выберите публикацию из ветки `main` и каталога `/docs`.

## WinGet

После публикации первого MSI создайте манифест пакета для `winget-pkgs` по [инструкции Microsoft](https://learn.microsoft.com/windows/package-manager/package/repository). Предлагаемый идентификатор — `osoTEC.Laywerty`, архитектура x64, тип установщика WiX MSI, область установки `user`, минимальная версия ОС `10.0.26100.0`.

Для готового MSI скрипт создаёт три файла манифеста с точной версией, SHA-256 и URL GitHub Releases:

```powershell
$manifest = & ./tools/release/New-WinGetManifest.ps1 -Package $msi -OutputDirectory $output
winget validate $manifest.FullName
```

Проверьте установку и удаление в чистой Windows Sandbox и отправьте манифест в `microsoft/winget-pkgs`. После одобрения Microsoft пакет будет доступен в публичном каталоге WinGet.
