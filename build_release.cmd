@echo off
chcp 65001 >nul
setlocal enabledelayedexpansion

set "CONFIG=Release"
set "OUTPUT_DIR=Release"
set "PROJECT_DIR=src\Dictate"

echo ========================================
echo Сборка релиза Dictate
echo ========================================

:: Проверка должна завершиться до очистки Release. Статусы PowerShell:
:: 0 — exe не запущен, 1 — exe запущен/путь процесса неизвестен, 2 — ошибка проверки.
powershell -NoProfile -Command "try { $target = [IO.Path]::GetFullPath('%OUTPUT_DIR%\Dictate.exe'); $processes = @(Get-Process -Name Dictate -ErrorAction SilentlyContinue); $running = @($processes | Where-Object { $_.Path -and [IO.Path]::GetFullPath($_.Path) -eq $target }); $unknown = @($processes | Where-Object { -not $_.Path }); if ($running.Count -gt 0 -or $unknown.Count -gt 0) { exit 1 }; exit 0 } catch { exit 2 }"
if %ERRORLEVEL% equ 0 goto :wipe
if %ERRORLEVEL% equ 1 goto :release_running
echo ОШИБКА: не удалось проверить, запущен ли Dictate.exe. Папка Release не изменялась.
exit /b 1

:release_running
echo ОШИБКА: Dictate.exe из папки %OUTPUT_DIR% ещё запущен и держит файл.
echo Закройте приложение - значок в трее, пункт "Выход" - и запустите сборку снова.
exit /b 1

:wipe
:: Очистка папки Release
if exist "%OUTPUT_DIR%" (
    echo Очистка папки %OUTPUT_DIR%...
    rmdir /s /q "%OUTPUT_DIR%"
)
if exist "%OUTPUT_DIR%" (
    echo ОШИБКА: папку %OUTPUT_DIR% не удалось полностью очистить, файлы заняты другим процессом.
    exit /b 1
)
if not exist "%OUTPUT_DIR%" (
    mkdir "%OUTPUT_DIR%"
    if errorlevel 1 (
        echo ОШИБКА: не удалось создать папку %OUTPUT_DIR%.
        exit /b 1
    )
)

:: Сборка самодостаточного exe
echo Сборка проекта (self-contained)...
dotnet publish "%PROJECT_DIR%\Dictate.csproj" ^
    -c %CONFIG% ^
    -r win-x64 ^
    --self-contained true ^
    -p:PublishSingleFile=true ^
    -p:IncludeNativeLibrariesForSelfExtract=true ^
    -p:EnableCompressionInSingleFile=true ^
    -p:DebugType=None ^
    -p:DebugSymbols=false ^
    -o "%OUTPUT_DIR%"

if %ERRORLEVEL% neq 0 (
    echo ОШИБКА: Сборка не удалась
    exit /b 1
)

:: Удаление лишних файлов .lib и .pdb
echo Удаление лишних файлов...
del /q "%OUTPUT_DIR%\*.lib" 2>nul
del /q "%OUTPUT_DIR%\*.pdb" 2>nul

:: Проверка результатов
if not exist "%OUTPUT_DIR%\Dictate.exe" (
    echo ОШИБКА: Dictate.exe не найден
    exit /b 1
)

echo ========================================
echo Успешно! Файлы в папке %OUTPUT_DIR%:
dir "%OUTPUT_DIR%" /b
echo Размер exe:
powershell -Command "(Get-Item '%OUTPUT_DIR%\Dictate.exe').Length / 1MB"
echo ========================================
echo Готово: %OUTPUT_DIR%\Dictate.exe

endlocal
exit /b 0
