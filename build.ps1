$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$src = Join-Path $PSScriptRoot "Program.cs"
$out = Join-Path $PSScriptRoot "Dishonored2Trainer.exe"

& $csc /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ /out:$out `
    /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
    $src

if ($LASTEXITCODE -ne 0) {
    Write-Error "Build failed with exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}
Write-Host "Built: $out"
