$ErrorActionPreference='Stop'
$taskRepo=Split-Path -Parent $PSScriptRoot
$taskOutput=Join-Path $taskRepo 'artifacts\Admin-compacto'
dotnet publish (Join-Path $taskRepo 'src\RufusMapEditor.Admin\RufusMapEditor.Admin.csproj') `
 -c Release -r win-x64 --self-contained true `
 -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
 -p:EnableCompressionInSingleFile=true -o $taskOutput
if($LASTEXITCODE -ne 0){throw 'La compilacion del Admin compacto ha fallado.'}
Write-Output ('Ejecutable compacto preparado en '+$taskOutput+'. Instalar solo con el Admin cerrado.')
