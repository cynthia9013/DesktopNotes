param([switch]$Check)

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (!(Test-Path -LiteralPath $compiler)) {
    throw 'A 64-bit Windows installation with .NET Framework 4.x is required.'
}

Push-Location $PSScriptRoot
try {
    New-Item -ItemType Directory -Force dist/Fonts,work | Out-Null
    foreach ($name in @('NotoSerifSC-Regular.otf', 'NotoSerifSC-OFL.txt')) {
        $source = Join-Path 'assets/Fonts' $name
        $destination = Join-Path 'dist/Fonts' $name
        if (!(Test-Path -LiteralPath $destination) -or
            (Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $destination).Hash) {
            Copy-Item -LiteralPath $source -Destination $destination
        }
    }

    $exe = Join-Path $PSScriptRoot 'dist\DesktopNotes.exe'
    $layout = Join-Path $PSScriptRoot 'src\Note.xaml'
    $code = Join-Path $PSScriptRoot 'src\DesktopNotes.cs'
    $references = @(
        'System.Xaml.dll', 'System.IO.Compression.FileSystem.dll', 'System.IO.Compression.dll',
        'System.Windows.Forms.dll', 'System.Drawing.dll',
        "$framework\WPF\PresentationFramework.dll", "$framework\WPF\PresentationCore.dll", "$framework\WPF\WindowsBase.dll"
    ) | ForEach-Object { "/r:$_" }
    & $compiler '/nologo' '/target:winexe' "/out:$exe" "/resource:$layout,Note.xaml" @references $code
    if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE." }
    if ($Check) {
        $process = Start-Process -FilePath $exe -ArgumentList '--check' -WindowStyle Hidden -Wait -PassThru
        if ($process.ExitCode -ne 0) {
            if (Test-Path -LiteralPath work/check-error.txt) { Get-Content -LiteralPath work/check-error.txt }
            throw "Self-check failed with exit code $($process.ExitCode)."
        }
        Write-Output 'Self-check passed.'
    }
    Write-Output $exe
} finally {
    Pop-Location
}
