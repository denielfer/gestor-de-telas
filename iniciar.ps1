$ErrorActionPreference = 'Stop'
$projectFile = Join-Path $PSScriptRoot 'src\TelaPortatil\TelaPortatil.csproj'
$buildRoot = Join-Path $PSScriptRoot 'artifacts\unificado'
$outputRoot = Join-Path $PSScriptRoot 'dist'
$appFile = Join-Path $outputRoot 'TelaPortatil.exe'
if (Get-Process -Name 'TelaPortatil' -ErrorAction SilentlyContinue) {
    if (Test-Path $appFile) {
        & $appFile --exit | Out-Null
    }
    $deadline = (Get-Date).AddSeconds(3)
    while ((Get-Date) -lt $deadline -and (Get-Process -Name 'TelaPortatil' -ErrorAction SilentlyContinue)) {
        Start-Sleep -Milliseconds 100
    }
    if (Get-Process -Name 'TelaPortatil' -ErrorAction SilentlyContinue) {
        Stop-Process -Name 'TelaPortatil' -Force -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 200
    }
}
dotnet publish $projectFile -c Release --self-contained false --artifacts-path $buildRoot -o $outputRoot --nologo -m:1
if ($LASTEXITCODE -ne 0) { throw 'A compilação falhou.' }
Start-Process -FilePath $appFile -WindowStyle Hidden
