# Сборка TaskbarLockMenu. SDK не требуется — используется компилятор C# из состава
# .NET Framework 4, который присутствует в любой установке Windows.
#
# Build TaskbarLockMenu. No SDK required: uses the C# compiler shipped with the
# .NET Framework 4 runtime present in every Windows installation.

$ErrorActionPreference = 'Stop'

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpf = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'
$out = Join-Path $PSScriptRoot 'TaskbarLockMenu.exe'

if (-not (Test-Path $csc)) {
    throw "Компилятор не найден / compiler not found: $csc"
}

# /codepage:65001 обязателен: иначе csc прочитает исходник в системной кодировке
# и покорёжит строковые литералы с кириллицей.
# /codepage:65001 is mandatory: without it csc reads the source in the system code
# page and corrupts every Cyrillic string literal.
& $csc /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ `
    /out:$out `
    /r:"$wpf\UIAutomationClient.dll" `
    /r:"$wpf\UIAutomationTypes.dll" `
    /r:"$wpf\WindowsBase.dll" `
    (Join-Path $PSScriptRoot 'Program.cs') `
    (Join-Path $PSScriptRoot 'MenuWindow.cs')

if ($LASTEXITCODE -ne 0) { throw "Сборка не удалась / build failed ($LASTEXITCODE)" }

Write-Output "Собрано / built: $out"
