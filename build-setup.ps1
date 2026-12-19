param([switch]$Tests, [switch]$PackageOnly)
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    if ($PackageOnly) {
        if ((Get-FileHash -LiteralPath .\dist\SkydiveMCP.exe -Algorithm SHA256).Hash -ne 'e6c9d744c373eb708404cc36ba90a1c25416719dac8b3791ab077a97c1104d25') {throw 'Use the verified v1.3.0 bridge or build from source without -PackageOnly'}
    } else {
        & .\build.ps1 -Tests:$Tests
    }
    $csc=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $flags=@('/nologo','/platform:x64','/optimize+','/utf8output','/codepage:65001','/warn:4',
        '/r:System.Core.dll','/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll',
        '/resource:dist\SkydiveMCP.exe,SkydiveMCP.exe','/resource:installer\content\SKILL.md,SKILL.md',
        '/resource:installer\content\skydive-policy.md,policy.md','/resource:THIRD-PARTY.txt,THIRD-PARTY.txt',
        '/resource:LICENSE,LICENSE','installer\Installation.cs','installer\Setup.cs')
    & $csc /target:winexe /win32manifest:installer\setup.manifest /out:dist\Skydive-Codex-Setup-1.3.0.exe @flags
    if($LASTEXITCODE -ne 0){throw 'Installer build failed'}
    if($Tests){
        & $csc /target:exe /main:SetupTests /out:dist\SetupTests.exe @flags qa\SetupTests.cs
        if($LASTEXITCODE -ne 0){throw 'Installer test build failed'}
    }
} finally {Pop-Location}
