param([switch]$Tests)
$ErrorActionPreference='Stop'
$fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$csc=Join-Path $fx 'csc.exe'
$opts=@('/nologo','/platform:x64','/optimize+','/target:exe','/utf8output','/codepage:65001','/warn:4','/r:System.Core.dll','/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Xml.Linq.dll','/r:System.Security.dll')
$opts+=@('WindowsBase.dll','UIAutomationTypes.dll','UIAutomationClient.dll') | ForEach-Object { '/r:'+(Join-Path $fx ('WPF\'+$_)) }
Push-Location -LiteralPath $PSScriptRoot
try {
  if(!(Test-Path -LiteralPath .\dist)){New-Item -ItemType Directory -Path .\dist | Out-Null}
  $sources=@(Get-ChildItem -LiteralPath .\src -File -Filter '*.cs' | Select-Object -ExpandProperty FullName)
  & $csc @opts /out:dist\SkydiveMCP.exe @sources
  if($LASTEXITCODE -ne 0){throw 'MCP build failed'}
  if($Tests){
    & $csc @opts /out:dist\BridgeFixture.exe /main:SkydiveBridge.LiveFixture @sources qa\LiveFixture.cs
    if($LASTEXITCODE -ne 0){throw 'Fixture build failed'}
    & $csc @opts /define:SKYDIVE_PANEL_FIXTURE /out:dist\PanelSetupFixture.exe @sources
    if($LASTEXITCODE -ne 0){throw 'Panel setup fixture build failed'}
    & $csc @opts /define:SKYDIVE_INTERRUPT_REPLY /out:dist\InterruptedReplyFixture.exe @sources
    if($LASTEXITCODE -ne 0){throw 'Interrupted reply fixture build failed'}
    & $csc @opts /out:dist\Tests.exe /main:SkydiveBridge.Tests @sources qa\Tests.cs
    if($LASTEXITCODE -ne 0){throw 'Test build failed'}
    & $csc @opts /define:SKYDIVE_FIXTURE /out:dist\ResidentFixture.exe /main:SkydiveBridge.ResidentFixture @sources qa\ResidentFixture.cs
    if($LASTEXITCODE -ne 0){throw 'Resident fixture build failed'}
    & $csc @opts /define:SKYDIVE_FIXTURE,GOAL_FIXTURE /out:dist\GoalFixture.exe /main:SkydiveBridge.Server @sources qa\GoalFixture.cs
    if($LASTEXITCODE -ne 0){throw 'Goal fixture build failed'}
  }
} finally { Pop-Location }
