$ErrorActionPreference = 'Stop'
$compiler = @('Framework64', 'Framework') |
    ForEach-Object { Join-Path $env:WINDIR "Microsoft.NET/$_/v4.0.30319/csc.exe" } |
    Where-Object { Test-Path -LiteralPath $_ } |
    Select-Object -First 1
if (!$compiler) { throw 'The .NET Framework 4.x C# compiler was not found.' }

Push-Location -LiteralPath $PSScriptRoot
try {
    New-Item -ItemType Directory -Path 'dist' -Force | Out-Null
    & $compiler /nologo /codepage:65001 /target:winexe /platform:anycpu /optimize+ /warnaserror+ /win32icon:HoldAssistant.ico /resource:LICENSE,LICENSE /resource:GameHoldStatus.lua,GameHoldStatus.lua /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /out:dist/GameHoldAssistant.exe HoldAssistant.cs HotkeyProfiles.cs CeWorkspace.cs CeScript.cs MacroEngine.cs MacroPages.cs ScriptTools.cs StepList.cs ScriptDialogs.cs WindowMemory.cs
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed (exit code $LASTEXITCODE)." }
    Write-Output (Join-Path $PSScriptRoot 'dist/GameHoldAssistant.exe')
} finally {
    Pop-Location
}
