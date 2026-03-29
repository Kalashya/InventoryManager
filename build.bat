@echo off
setlocal enabledelayedexpansion
echo ========================================
echo Building Inventory Manager
echo ========================================

REM Check if VINTAGE_STORY environment variable is set
if not defined VINTAGE_STORY (
    echo ERROR: VINTAGE_STORY environment variable is not set.
    echo Please set it to your Vintage Story installation path.
    echo Example: set VINTAGE_STORY=D:\Vintagestory
    pause
    exit /b 1
)

echo Using Vintage Story path: %VINTAGE_STORY%

REM Auto-detect target framework from Vintagestory.runtimeconfig.json
REM VS 1.22+ uses .NET 10, VS 1.21.x uses .NET 8
set VINTAGE_STORY_TFM=net8.0
if exist "%VINTAGE_STORY%\Vintagestory.runtimeconfig.json" (
    for /f %%A in ('powershell -NoProfile -Command "$c=Get-Content \"%VINTAGE_STORY%\Vintagestory.runtimeconfig.json\" -Raw; if($c -match 'net10'){Write-Output 'net10'}"') do (
        if "%%A"=="net10" set VINTAGE_STORY_TFM=net10.0
    )
)
echo Detected target framework: !VINTAGE_STORY_TFM!

REM Build the project
echo Building project...
dotnet build --configuration Release

if %ERRORLEVEL% neq 0 (
    echo Build failed!
    pause
    exit /b 1
)

REM Create temporary directory for packaging
set TEMP_DIR=bin\package
if exist "%TEMP_DIR%" rd /s /q "%TEMP_DIR%"
mkdir "%TEMP_DIR%"

REM Copy files to temp directory
echo Copying files for packaging...
copy /Y "bin\InventoryManager.dll" "%TEMP_DIR%\" >nul
copy /Y "bin\modinfo.json" "%TEMP_DIR%\" >nul

REM Copy assets if they exist
if exist "bin\assets" (
    echo Copying assets...
    xcopy /E /I /Y "bin\assets" "%TEMP_DIR%\assets" >nul
)

REM Create ZIP file
set MOD_FILE=%APPDATA%\VintagestoryData\Mods\InventoryManager.zip
echo Creating mod package...
powershell -Command "Compress-Archive -Path '%TEMP_DIR%\*' -DestinationPath '%MOD_FILE%' -Force"

REM Cleanup
rd /s /q "%TEMP_DIR%"

REM Remove old folder-based installation if it exists
set OLD_DIR=%APPDATA%\VintagestoryData\Mods\inventorymanager
if exist "%OLD_DIR%" (
    echo Removing old folder-based installation...
    rd /s /q "%OLD_DIR%"
)

echo.
echo ========================================
echo Build complete!
echo ========================================
echo Mod installed to: %MOD_FILE%
echo.
echo Features and Controls:
echo - Loot Filter: Ctrl+B to open blacklist GUI
echo - Delete Items: Alt+Q on hovered item (uses trashcan safety)
echo - Sort Inventory: Ctrl+S (A-Z alphabetical sort)
echo - Push to Containers: Ctrl+P (20 block radius)
echo - Restock from Containers: Ctrl+R
echo.
echo You can now launch Vintage Story!
echo ========================================
