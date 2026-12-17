param(
    [Parameter(Mandatory)]
    [string] $PublishDirectory
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$exe = (Resolve-Path (Join-Path $PublishDirectory 'DocxToMd.exe')).Path
$testFile = Join-Path (Split-Path $exe) "DocxToMd activation $([guid]::NewGuid().ToString('N')).markdown"
[IO.File]::WriteAllText($testFile, "# File activation smoke test")

function Test-UnpackagedLaunch {
    param(
        [string[]] $Arguments,
        [string] $ExpectedStatusText
    )

    $startParameters = @{
        FilePath = $exe
        WorkingDirectory = Split-Path $exe
        PassThru = $true
    }
    if ($Arguments.Count -gt 0) { $startParameters.ArgumentList = $Arguments }
    $process = Start-Process @startParameters
    try {
        if ($process.WaitForExit(10000)) {
            throw ('Unpackaged startup failed: exit code 0x{0:X8}.' -f ($process.ExitCode -band 0xffffffffL))
        }

        $process.Refresh()
        if ($process.MainWindowHandle -eq 0) {
            throw 'Unpackaged startup did not create a main window.'
        }

        if ($ExpectedStatusText) {
            $deadline = [DateTime]::UtcNow.AddSeconds(15)
            $opened = $false
            do {
                try {
                    $value = @(& winapp ui get-value StatusText --json --on local -a "$($process.Id)" 2>$null)
                    if ($LASTEXITCODE -eq 0) {
                        $status = ($value -join "`n") | ConvertFrom-Json
                        if ([string]$status.text -like "*$ExpectedStatusText*") {
                            $opened = $true
                            break
                        }
                    }
                }
                catch { }
                Start-Sleep -Milliseconds 250
            } while ([DateTime]::UtcNow -lt $deadline)
            if (-not $opened) {
                throw "Unpackaged launch did not open the requested file: $ExpectedStatusText"
            }
        }

        if (-not $process.CloseMainWindow()) {
            throw 'Could not close the unpackaged main window.'
        }
        if (-not $process.WaitForExit(10000)) {
            throw 'Unpackaged application did not exit after closing its window.'
        }
        if ($process.ExitCode -ne 0) {
            throw ('Unpackaged shutdown failed: exit code 0x{0:X8}.' -f ($process.ExitCode -band 0xffffffffL))
        }
    }
    finally {
        if (-not $process.HasExited) {
            Stop-Process -Id $process.Id
        }
        $process.Dispose()
    }
}

try {
    Test-UnpackagedLaunch -Arguments @() -ExpectedStatusText ''
    Test-UnpackagedLaunch -Arguments @("`"$testFile`"") -ExpectedStatusText (Split-Path $testFile -Leaf)
    $relativePath = ".\$([IO.Path]::GetFileName($testFile))"
    Test-UnpackagedLaunch -Arguments @("`"$relativePath`"") -ExpectedStatusText (Split-Path $testFile -Leaf)
    Write-Output 'Unpackaged startup, absolute and relative command-line file opening, and shutdown succeeded.'
    $global:LASTEXITCODE = 0
}
finally {
    Remove-Item -LiteralPath $testFile -ErrorAction SilentlyContinue
}
