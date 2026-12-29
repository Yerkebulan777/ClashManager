# ClashManager

Плагин для Navisworks Manage 2026 и 2027. Проверяет коллизии в моделях NWC и сохраняет отчёты в Excel, HTML и XML.

## Установка без сборки

[Скачать ClashManager v1.1.0 для Navisworks Manage 2026 и 2027 (ZIP)](https://github.com/Yerkebulan777/ClashManager/releases/download/v1.1.0/ClashManager-v1.1.0-Navisworks-2026-2027.zip)

Один архив содержит плагин для обеих версий Navisworks. Для работы нужны Windows x64 и .NET Framework 4.8.

1. Закройте Navisworks и распакуйте ZIP.
2. Нажмите **Win + R**, вставьте `%AppData%\Autodesk\ApplicationPlugins` и нажмите **Enter**. Если папки нет, создайте её.
3. Скопируйте туда папку `ClashManager.bundle` из архива. При обновлении замените прежнюю папку целиком.
4. Проверьте, что файл манифеста находится по пути `%AppData%\Autodesk\ApplicationPlugins\ClashManager.bundle\PackageContents.xml`.
5. Запустите Navisworks Manage и откройте **ClashManager**.

## Документация

[Руководство пользователя ClashManager](docs/guide.md)

## Сборка и установка

Нужны Windows x64, .NET SDK, .NET Framework 4.8 Developer Pack и Navisworks Manage выбранного года. Закройте Navisworks и выполните команды из корня проекта. Для установки под обе версии повторите команды с `$year = 2027`.

~~~powershell
$year = 2026
dotnet test ClashManager.Tests/ClashManager.Tests.csproj -c Release -p:NavisworksYear=$year -p:DeployNavisworksBundle=false
dotnet build ClashManager.csproj -c Release -p:NavisworksYear=$year
~~~

Сборка устанавливает плагин для текущего пользователя в общий пакет `%AppData%\Autodesk\ApplicationPlugins\ClashManager.bundle`. Navisworks 2026 загружает DLL из `Contents\v23`, а 2027 из `Contents\v24`. При сборке одной версии файлы другой сохраняются. Заготовки поиска у обеих версий общие, поэтому после обновления пересоберите обе: сборка без поддержки скобок читает заготовку так, будто их нет (исключения спрячут другие элементы), а при сохранении или удалении заготовки стирает их из файла.

Без `NavisworksYear` сборка выбирает 2026, а при наличии только 2027 выбирает её. Для нестандартного каталога добавьте к обеим командам `-p:NavisworksInstallDir="D:\Autodesk\Navisworks Manage 2027"` и укажите соответствующий год.
