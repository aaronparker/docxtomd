param(
    [Parameter(Mandatory)]
    [string] $PublishDirectory
)

$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path (Join-Path $PublishDirectory 'DocxToMd.exe')).Path
$process = Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -PassThru
try {
    if ($process.WaitForExit(10000)) {
        throw ('Unpackaged startup failed: exit code 0x{0:X8}.' -f ($process.ExitCode -band 0xffffffffL))
    }

    $process.Refresh()
    if ($process.MainWindowHandle -eq 0) {
        throw 'Unpackaged startup did not create a main window.'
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
    Write-Output 'Unpackaged startup and shutdown succeeded.'
}
finally {
    if (-not $process.HasExited) {
        Stop-Process -Id $process.Id
    }
    $process.Dispose()
}
