param([Parameter(Mandatory)][string]$GameRoot,[Parameter(Mandatory)][string]$Compiler,[string]$Output=(Join-Path $PSScriptRoot 'build'))
$ErrorActionPreference='Stop'
$managed=Join-Path $GameRoot 'NuclearOption_Data/Managed'
$core=Join-Path $GameRoot 'BepInEx/core'
if(!(Test-Path -LiteralPath $Compiler)){throw 'Provide a local C# compiler (csc.exe).'}
New-Item -ItemType Directory -Path $Output -Force|Out-Null
$refs=@(Get-ChildItem -LiteralPath $managed -Filter '*.dll'|ForEach-Object {'/reference:'+$_.FullName})
$refs+=@('BepInEx.dll','0Harmony.dll')|ForEach-Object {'/reference:'+(Join-Path $core $_)}
& $Compiler /noconfig /nologo /target:library /langversion:latest /nostdlib+ ('/out:'+(Join-Path $Output 'StagedReconPrototype.dll')) @refs (Join-Path $PSScriptRoot 'src/StagedReconPrototype.cs') (Join-Path $PSScriptRoot 'src/PathfinderRegressionBench.cs')
if($LASTEXITCODE-ne0){throw 'Compilation failed'}
Get-FileHash (Join-Path $Output 'StagedReconPrototype.dll') -Algorithm SHA256
