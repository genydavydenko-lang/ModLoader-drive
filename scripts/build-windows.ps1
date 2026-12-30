param(
    [switch]$FrameworkDependent,
    [switch]$SkipTests
)

# Builds ModLoader.drive V0.0.1 for Windows x64 Release.
# By default the app is published self-contained: the target PC does not need .NET installed.
# Use -FrameworkDependent to publish a smaller build that needs the .NET 8 Desktop Runtime.

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$project = "src/ModLoader.UI/ModLoader.UI.csproj"
$output = "dist/ModLoader.drive-win-x64"

Write-Host "==> Восстановление пакетов"
dotnet restore ModLoader.drive.sln
if ($LASTEXITCODE -ne 0) { throw "dotnet restore завершился с ошибкой" }

if (-not $SkipTests) {
    Write-Host "==> Модульные тесты (без сети)"
    dotnet test tests/ModLoader.Tests/ModLoader.Tests.csproj -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw "Тесты не пройдены" }
}

Write-Host "==> Публикация Windows x64 Release в $output"
$selfContained = if ($FrameworkDependent) { "false" } else { "true" }
if (Test-Path $output) { Remove-Item -Recurse -Force $output }

dotnet publish $project -c Release -r win-x64 --self-contained $selfContained -o $output
if ($LASTEXITCODE -ne 0) { throw "dotnet publish завершился с ошибкой" }

$exe = Join-Path $output "ModLoader.drive.exe"
$config = Join-Path $output "config/sources.json"
if (-not (Test-Path $exe)) { throw "Не найден $exe" }
if (-not (Test-Path $config)) { throw "Не найден $config" }

Write-Host ""
Write-Host "Готово: $exe"
Write-Host "Размер папки:"
[math]::Round((Get-ChildItem -Recurse $output | Measure-Object Length -Sum).Sum / 1MB, 1)
