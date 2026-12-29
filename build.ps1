$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
& $compiler /nologo /target:winexe /platform:anycpu /optimize+ /out:"$PSScriptRoot\CapsLang.exe" "$PSScriptRoot\CapsLang.cs"
if ($LASTEXITCODE) { throw 'Build failed' }
