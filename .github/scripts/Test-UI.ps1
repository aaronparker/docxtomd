param(
    [Parameter(Mandatory)]
    [ValidateSet('sandbox', 'local')]
    [string] $Target,

    [int] $AppPid = 0,

    [ValidateSet('sandbox', 'local')]
    [string] $AppScope,

    [ValidateNotNullOrEmpty()]
    [string] $WorkflowId = [guid]::NewGuid().ToString('N'),

    [string] $ArtifactDirectory = (Join-Path $PSScriptRoot 'ui-test-artifacts')
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$ScopeArgs = if ($Target -eq 'sandbox') { @('--on', 'sandbox') } else { @('--on', 'local') }
$previousWorkflowId = $env:WINAPP_UI_WORKFLOW_ID
$env:WINAPP_UI_WORKFLOW_ID = $WorkflowId
$results = [Collections.Generic.List[object]]::new()
$screenshots = [Collections.Generic.List[string]]::new()
$uiStarted = $false
$uniqueName = "DocxToMd-UI-{0}" -f [guid]::NewGuid().ToString('N').Substring(0, 12)
$sourceCopyHost = [IO.Path]::Combine([Environment]::GetFolderPath('MyDocuments'), "$uniqueName.docx")
$secondSourceCopyHost = [IO.Path]::Combine([Environment]::GetFolderPath('MyDocuments'), "$uniqueName-second.docx")
$savedOutputPath = $null
$outputDirectory = $null

function Invoke-WinAppChecked {
    param([string[]] $Arguments)
    $global:LASTEXITCODE = $null
    $output = @(& winapp @Arguments)
    $code = $global:LASTEXITCODE
    if ($null -eq $code -or $code -ne 0) {
        throw "winapp $($Arguments -join ' ') failed (exit $code). $($output -join "`n")"
    }
    $output
}

function Invoke-Ui {
    param([string[]] $Arguments, [string] $Window)
    $selector = if ($Window) { @('-w', $Window) } else { @('-a', "$AppPid") }
    Invoke-WinAppChecked (@('ui') + $Arguments + $ScopeArgs + $selector)
}

function Test-UI {
    param([string] $Name, [scriptblock] $Script)
    try {
        & $Script | Out-Null
        $results.Add(@{ name = $Name; status = 'PASS' })
    } catch {
        $results.Add(@{ name = $Name; status = 'FAIL'; detail = "$_" })
    }
}

function Save-Screenshot {
    param([string] $Name)
    $path = Join-Path $ArtifactDirectory $Name
    if (Test-Path -LiteralPath $path) { throw "Choose a new evidence path: $path" }
    Invoke-Ui @('screenshot', '--output', $path) -Window $hwnd | Out-Null
    if (-not (Test-Path -LiteralPath $path -Type Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) {
        throw "Screenshot was not delivered: $path"
    }
    $screenshots.Add($path)
}

try {
    $ArtifactDirectory = [IO.Path]::GetFullPath($ArtifactDirectory)
    New-Item -ItemType Directory -Force -Path $ArtifactDirectory | Out-Null

    if ($AppPid -lt 0) { throw 'AppPid must be positive, or zero to launch.' }
    if ($AppPid -gt 0) {
        if ($AppScope -ne $Target) {
            throw 'Reusing a PID requires matching AppScope and Target.'
        }
    } else {
        $project = (Resolve-Path (Join-Path $PSScriptRoot '..\..\src\DocxToMd\DocxToMd.csproj')).Path
        $arch = 'x64'
        $launchArgs = @('run', $project, '--arch', $arch) + $ScopeArgs + @('--detach', '--json')
        $launch = Invoke-WinAppChecked $launchArgs | ConvertFrom-Json
        if ($launch.Error -or -not $launch.ProcessId -or [int]$launch.ProcessId -le 0) {
            throw "No app ProcessId. $($launch.Error)"
        }
        $AppPid = [int]$launch.ProcessId
    }

    $uiStarted = $true
    $windows = @(Invoke-Ui @('list-windows', '--json') | ConvertFrom-Json)
    $main = $windows | Where-Object {
        $_.hwnd -and $_.hwnd -ne '0' -and $_.title -eq 'DocxToMd'
    } | Select-Object -First 1
    if (-not $main) { throw 'No DocxToMd window found in the selected target.' }
    $hwnd = [string]$main.hwnd

    Invoke-Ui @('invoke', 'SettingsItem') -Window $hwnd | Out-Null
    $destination = Invoke-Ui @('get-value', 'DefaultDestinationText', '--json') -Window $hwnd | ConvertFrom-Json
    $outputDirectory = [string]$destination.text
    if ([string]::IsNullOrWhiteSpace($outputDirectory) -or $outputDirectory -eq 'No default folder selected') {
        throw 'No conversion destination is configured for the UI test.'
    }
    Invoke-Ui @('invoke', 'WorkspaceNav') -Window $hwnd | Out-Null

    Test-UI 'Startup reaches the workspace' {
        Invoke-Ui @('wait-for', 'OpenButton', '-p', 'IsEnabled', '--value', 'True', '-t', '10000') -Window $hwnd
    }

    Test-UI 'Initial screenshot delivered' { Save-Screenshot '01-initial.png' }

    Test-UI 'Select multiple DOCX files without starting conversion' {
        Invoke-Ui @('invoke', 'ConvertNav') -Window $hwnd
        Invoke-Ui @('wait-for', 'ConversionList', '-t', '3000') -Window $hwnd
        Invoke-Ui @('invoke', 'AddFilesButton') -Window $hwnd
        Start-Sleep -Milliseconds 1000
        $allWindows = @(Invoke-WinAppChecked (@('ui', 'list-windows', '--json') + $ScopeArgs) | ConvertFrom-Json)
        $picker = $allWindows | Where-Object {
            $_.hwnd -and [string]$_.ownerHwnd -eq $hwnd -and $_.title -eq 'Open'
        } | Select-Object -First 1
        if (-not $picker) { throw 'Open file picker did not appear.' }
        $pickerHwnd = [string]$picker.hwnd
        Invoke-Ui @('wait-for', '1148', '--type', 'Edit', '-t', '5000') -Window $pickerHwnd
        Start-Sleep -Milliseconds 500
        $source = (Resolve-Path (Join-Path $PSScriptRoot '..\..\reference\Lorem Ipsum document.docx')).Path
        Copy-Item -LiteralPath $source -Destination $sourceCopyHost -Force
        Copy-Item -LiteralPath $source -Destination $secondSourceCopyHost -Force
        if ($Target -eq 'sandbox') {
            $snapshot = Invoke-WinAppChecked @('target', 'snapshot', 'sandbox', '--json') | ConvertFrom-Json
            if (-not $snapshot.workRoot) { throw 'No live guest workRoot.' }
            Invoke-WinAppChecked @('target', 'push', 'sandbox', $sourceCopyHost, "Reference\$uniqueName.docx")
            Invoke-WinAppChecked @('target', 'push', 'sandbox', $secondSourceCopyHost, "Reference\$uniqueName-second.docx")
            $source = $snapshot.workRoot.TrimEnd('\') + "\Reference\$uniqueName.docx"
            $secondSource = $snapshot.workRoot.TrimEnd('\') + "\Reference\$uniqueName-second.docx"
        } else {
            $source = $sourceCopyHost
            $secondSource = $secondSourceCopyHost
        }
        $script:singleSourcePath = $source
        $script:secondSourcePath = $secondSource
        Invoke-Ui @('set-value', '1148', "`"$source`" `"$secondSource`"", '--type', 'Edit') -Window $pickerHwnd
        Invoke-Ui @('invoke', '1', '--type', 'Button') -Window $pickerHwnd
        Invoke-Ui @('wait-for', 'ConversionList', '-t', '5000') -Window $hwnd
        Invoke-Ui @('wait-for', 'StatusText', '--value', '0/2 completed', '--contains', '-t', '3000') -Window $hwnd
        Invoke-Ui @('wait-for', 'BatchConvertButton', '-p', 'IsEnabled', '--value', 'True', '-t', '3000') -Window $hwnd
    }

    Test-UI 'Cancelling batch confirmation leaves both files pending' {
        Invoke-Ui @('invoke', 'BatchConvertButton') -Window $hwnd
        Invoke-Ui @('wait-for', 'PrimaryButton', '-t', '3000') -Window $hwnd
        Invoke-Ui @('invoke', 'Cancel', '--type', 'Button') -Window $hwnd
        Invoke-Ui @('wait-for', 'PrimaryButton', '--gone', '-t', '3000') -Window $hwnd
        Invoke-Ui @('wait-for', 'StatusText', '--value', '0/2 completed', '--contains', '-t', '3000') -Window $hwnd
        Invoke-Ui @('wait-for', 'BatchConvertButton', '-p', 'IsEnabled', '--value', 'True', '-t', '3000') -Window $hwnd
    }

    Test-UI 'One confirmation converts both files and retains the list' {
        Invoke-Ui @('invoke', 'BatchConvertButton') -Window $hwnd
        Invoke-Ui @('wait-for', 'PrimaryButton', '-t', '3000') -Window $hwnd
        Invoke-Ui @('wait-for', 'WorkspaceNav', '-p', 'IsEnabled', '--value', 'False', '-t', '3000') -Window $hwnd
        Invoke-Ui @('invoke', 'PrimaryButton') -Window $hwnd
        Invoke-Ui @('wait-for', 'StatusText', '--value', '2/2 completed', '--contains', '-t', '120000') -Window $hwnd
        Invoke-Ui @('wait-for', 'StatusText', '--value', "$uniqueName.docx", '--contains', '-t', '3000') -Window $hwnd
        Invoke-Ui @('wait-for', 'ConversionList', '-t', '3000') -Window $hwnd
        Invoke-Ui @('wait-for', 'BatchConvertButton', '-p', 'IsEnabled', '--value', 'False', '-t', '3000') -Window $hwnd
        $rows = Invoke-Ui @('search', "$uniqueName-second.docx", '--type', 'ListItem', '--root', 'ConversionList', '--json') -Window $hwnd |
            ConvertFrom-Json
        if (@($rows.matches).Count -ne 1) { throw 'Expected one row for the second source document.' }
        Invoke-Ui @('invoke', [string]$rows.matches[0].selector, '--action', 'select') -Window $hwnd
        Invoke-Ui @('wait-for', 'StatusText', '--value', "$uniqueName-second.docx", '--contains', '-t', '3000') -Window $hwnd
        Save-Screenshot '02-converted-list.png'
    }

    Test-UI 'Switching pages does not open the preview in a browser' {
        $before = @(Invoke-WinAppChecked (@('ui', 'list-windows', '--json') + $ScopeArgs) | ConvertFrom-Json |
            Where-Object { $_.title -match 'preview\.docxtomd\.invalid' } |
            ForEach-Object { [string]$_.hwnd })
        Invoke-Ui @('invoke', 'WorkspaceNav') -Window $hwnd
        Invoke-Ui @('invoke', 'ConvertNav') -Window $hwnd
        Start-Sleep -Seconds 3
        $unexpected = @(Invoke-WinAppChecked (@('ui', 'list-windows', '--json') + $ScopeArgs) | ConvertFrom-Json |
            Where-Object { $_.title -match 'preview\.docxtomd\.invalid' -and [string]$_.hwnd -notin $before })
        if ($unexpected.Count) { throw 'Switching pages opened the internal preview URL externally.' }
    }

    Test-UI 'Markdown and conversion list retain independent state' {
        Invoke-Ui @('invoke', 'WorkspaceNav') -Window $hwnd
        Invoke-Ui @('wait-for', 'OpenButton', '-p', 'IsEnabled', '--value', 'True', '-t', '3000') -Window $hwnd
        $savedOutputPath = Join-Path $outputDirectory "$uniqueName.md"
        if ($Target -eq 'local') {
            if (-not (Test-Path -LiteralPath $savedOutputPath)) { throw 'Saved Markdown output was not retained.' }
        }
        Invoke-Ui @('invoke', 'OpenButton') -Window $hwnd
        Start-Sleep -Milliseconds 1000
        $picker = @(Invoke-WinAppChecked (@('ui', 'list-windows', '--json') + $ScopeArgs) | ConvertFrom-Json) |
            Where-Object { $_.hwnd -and [string]$_.ownerHwnd -eq $hwnd -and $_.title -eq 'Open' } |
            Select-Object -First 1
        if (-not $picker) { throw 'Open file picker did not appear.' }
        Invoke-Ui @('wait-for', '1148', '--type', 'Edit', '-t', '5000') -Window ([string]$picker.hwnd)
        Invoke-Ui @('set-value', '1148', $savedOutputPath, '--type', 'Edit') -Window ([string]$picker.hwnd)
        Invoke-Ui @('invoke', '1', '--type', 'Button') -Window ([string]$picker.hwnd)
        Invoke-Ui @('wait-for', 'MarkdownText', '-t', '5000') -Window $hwnd
        $markdown = Invoke-Ui @('get-value', 'MarkdownText', '--json') -Window $hwnd | ConvertFrom-Json
        if ([string]::IsNullOrWhiteSpace($markdown.text)) { throw 'Saved Markdown text is empty.' }
        Invoke-Ui @('invoke', 'ConvertNav') -Window $hwnd
        Invoke-Ui @('wait-for', 'StatusText', '--value', "$uniqueName-second.docx", '--contains', '-t', '3000') -Window $hwnd
        Invoke-Ui @('wait-for', 'StatusText', '--value', '2/2 completed', '--contains', '-t', '3000') -Window $hwnd
        Invoke-Ui @('invoke', 'WorkspaceNav') -Window $hwnd
        $restored = Invoke-Ui @('get-value', 'MarkdownText', '--json') -Window $hwnd | ConvertFrom-Json
        if ($restored.text -ne $markdown.text) { throw 'Markdown document changed after switching pages.' }
    }

    Test-UI 'Markdown search finds matches' {
        Invoke-Ui @('invoke', 'SettingsItem') -Window $hwnd
        $searchSetting = Invoke-Ui @('get-value', 'SearchBoxToggle', '--json') -Window $hwnd | ConvertFrom-Json
        try {
            if ($searchSetting.text -eq 'Off') {
                Invoke-Ui @('invoke', 'SearchBoxToggle', '--action', 'toggle-on') -Window $hwnd
            }
            Invoke-Ui @('invoke', 'WorkspaceNav') -Window $hwnd
            Invoke-Ui @('set-value', 'TextBox', 'Lorem', '--root', 'SearchBox') -Window $hwnd
            Invoke-Ui @('wait-for', 'SearchCount', '--value', 'matches', '--contains', '-t', '3000') -Window $hwnd
            $count = Invoke-Ui @('get-value', 'SearchCount', '--json') -Window $hwnd | ConvertFrom-Json
            if ($count.text -notmatch 'matches') { throw "Unexpected search count: $($count.text)" }
            Invoke-Ui @('invoke', 'ConvertNav') -Window $hwnd
            Invoke-Ui @('invoke', 'WorkspaceNav') -Window $hwnd
            $query = Invoke-Ui @('get-value', 'TextBox', '--root', 'SearchBox', '--json') -Window $hwnd | ConvertFrom-Json
            if ($query.text) { throw 'Search query was not reset when leaving Markdown.' }
        } finally {
            try {
                if ($searchSetting.text -eq 'Off') {
                    Invoke-Ui @('invoke', 'SettingsItem') -Window $hwnd
                    Invoke-Ui @('wait-for', 'SearchBoxToggle', '-p', 'IsEnabled', '--value', 'True', '-t', '3000') -Window $hwnd
                    Start-Sleep -Milliseconds 500
                    Invoke-Ui @('invoke', 'SearchBoxToggle', '--action', 'toggle-off') -Window $hwnd
                }
            } finally {
                Invoke-Ui @('invoke', 'WorkspaceNav') -Window $hwnd
            }
        }
    }

    Test-UI 'Reload action is available' {
        Invoke-Ui @('invoke', 'MoreButton') -Window $hwnd
        Invoke-Ui @('wait-for', 'ReloadButton', '-t', '3000') -Window $hwnd
    }

    Test-UI 'Markdown to Word confirmation cancels safely' {
        Invoke-Ui @('invoke', 'ConvertButton') -Window $hwnd
        Invoke-Ui @('wait-for', 'PrimaryButton', '-t', '3000') -Window $hwnd
        Invoke-Ui @('send-keys', 'escape', '--via', 'send-input') -Window $hwnd
        Invoke-Ui @('wait-for', 'PrimaryButton', '--gone', '-t', '3000') -Window $hwnd
    }

    Test-UI 'Clear list leaves the Markdown document intact' {
        Invoke-Ui @('invoke', 'ConvertNav') -Window $hwnd
        Invoke-Ui @('invoke', 'ClearListButton') -Window $hwnd
        Invoke-Ui @('wait-for', 'PrimaryButton', '-t', '3000') -Window $hwnd
        Invoke-Ui @('invoke', 'PrimaryButton') -Window $hwnd
        Invoke-Ui @('wait-for', 'StatusText', '--value', '0/0 completed', '--contains', '-t', '3000') -Window $hwnd
        Invoke-Ui @('invoke', 'WorkspaceNav') -Window $hwnd
        $markdown = Invoke-Ui @('get-value', 'MarkdownText', '--json') -Window $hwnd | ConvertFrom-Json
        if ([string]::IsNullOrWhiteSpace($markdown.text)) { throw 'Clearing the list removed the Markdown document.' }
    }

    Test-UI 'Markdown converts one Word source and retains edits across pages' {
        Invoke-Ui @('invoke', 'OpenButton') -Window $hwnd
        Start-Sleep -Milliseconds 1000
        $picker = @(Invoke-WinAppChecked (@('ui', 'list-windows', '--json') + $ScopeArgs) | ConvertFrom-Json) |
            Where-Object { $_.hwnd -and [string]$_.ownerHwnd -eq $hwnd -and $_.title -eq 'Open' } |
            Select-Object -First 1
        if (-not $picker) { throw 'Open file picker did not appear.' }
        Invoke-Ui @('wait-for', '1148', '--type', 'Edit', '-t', '5000') -Window ([string]$picker.hwnd)
        Invoke-Ui @('set-value', '1148', $script:singleSourcePath, '--type', 'Edit') -Window ([string]$picker.hwnd)
        Invoke-Ui @('invoke', '1', '--type', 'Button') -Window ([string]$picker.hwnd)
        Invoke-Ui @('wait-for', 'SourceName', '--value', "$uniqueName.docx", '--contains', '-t', '5000') -Window $hwnd
        Invoke-Ui @('wait-for', 'ConvertButton', '-p', 'IsEnabled', '--value', 'True', '-t', '3000') -Window $hwnd
        Invoke-Ui @('invoke', 'ConvertNav') -Window $hwnd
        Invoke-Ui @('invoke', 'WorkspaceNav') -Window $hwnd
        Invoke-Ui @('wait-for', 'SourceName', '--value', "$uniqueName.docx", '--contains', '-t', '3000') -Window $hwnd
        Invoke-Ui @('invoke', 'ConvertButton') -Window $hwnd
        Invoke-Ui @('wait-for', 'PrimaryButton', '-t', '120000') -Window $hwnd
        Invoke-Ui @('wait-for', 'ConvertNav', '-p', 'IsEnabled', '--value', 'False', '-t', '3000') -Window $hwnd
        Invoke-Ui @('invoke', 'PrimaryButton') -Window $hwnd
        Invoke-Ui @('wait-for', 'MarkdownText', '-p', 'IsReadOnly', '--value', 'False', '-t', '120000') -Window $hwnd
        Invoke-Ui @('set-value', 'MarkdownText', 'Edited Markdown result') -Window $hwnd
        Invoke-Ui @('invoke', 'ConvertNav') -Window $hwnd
        Invoke-Ui @('invoke', 'Close') -Window $hwnd
        Invoke-Ui @('wait-for', 'PrimaryButton', '-t', '3000') -Window $hwnd
        Invoke-Ui @('invoke', 'Cancel', '--type', 'Button') -Window $hwnd
        Invoke-Ui @('wait-for', 'PrimaryButton', '--gone', '-t', '3000') -Window $hwnd
        Invoke-Ui @('invoke', 'WorkspaceNav') -Window $hwnd
        $edited = Invoke-Ui @('get-value', 'MarkdownText', '--json') -Window $hwnd | ConvertFrom-Json
        if ($edited.text -ne 'Edited Markdown result') { throw 'Unsaved Markdown edits were not retained.' }
        Invoke-Ui @('invoke', 'MoreButton') -Window $hwnd
        Invoke-Ui @('invoke', 'CloseButton') -Window $hwnd
        Invoke-Ui @('wait-for', 'SecondaryButton', '-t', '3000') -Window $hwnd
        Invoke-Ui @('invoke', 'SecondaryButton') -Window $hwnd
    }

    Test-UI 'Batch output replacement still requires confirmation' {
        $firstOutput = Join-Path $outputDirectory "$uniqueName.md"
        if ($Target -eq 'local') { $originalHash = (Get-FileHash -LiteralPath $firstOutput).Hash }
        Invoke-Ui @('invoke', 'ConvertNav') -Window $hwnd
        Invoke-Ui @('invoke', 'AddFilesButton') -Window $hwnd
        Start-Sleep -Milliseconds 1000
        $picker = @(Invoke-WinAppChecked (@('ui', 'list-windows', '--json') + $ScopeArgs) | ConvertFrom-Json) |
            Where-Object { $_.hwnd -and [string]$_.ownerHwnd -eq $hwnd -and $_.title -eq 'Open' } |
            Select-Object -First 1
        if (-not $picker) { throw 'Open file picker did not appear.' }
        $pickerHwnd = [string]$picker.hwnd
        Invoke-Ui @('wait-for', '1148', '--type', 'Edit', '-t', '5000') -Window $pickerHwnd
        Start-Sleep -Milliseconds 500
        Invoke-Ui @('set-value', '1148', "`"$script:singleSourcePath`" `"$script:secondSourcePath`"", '--type', 'Edit') -Window $pickerHwnd
        Invoke-Ui @('invoke', '1', '--type', 'Button') -Window $pickerHwnd
        Invoke-Ui @('wait-for', 'BatchConvertButton', '-p', 'IsEnabled', '--value', 'True', '-t', '3000') -Window $hwnd
        Invoke-Ui @('invoke', 'BatchConvertButton') -Window $hwnd
        Invoke-Ui @('wait-for', 'PrimaryButton', '-t', '3000') -Window $hwnd
        Invoke-Ui @('invoke', 'PrimaryButton') -Window $hwnd
        Invoke-Ui @('wait-for', 'StatusText', '--value', "Saving $uniqueName.docx", '--contains', '-t', '120000') -Window $hwnd
        Invoke-Ui @('wait-for', 'PrimaryButton', '-t', '3000') -Window $hwnd
        Invoke-Ui @('invoke', 'Cancel', '--type', 'Button') -Window $hwnd
        Invoke-Ui @('wait-for', 'StatusText', '--value', "Saving $uniqueName-second.docx", '--contains', '-t', '120000') -Window $hwnd
        Invoke-Ui @('wait-for', 'PrimaryButton', '-t', '3000') -Window $hwnd
        Invoke-Ui @('invoke', 'PrimaryButton') -Window $hwnd
        Invoke-Ui @('wait-for', 'StatusText', '--value', '1/2 completed', '--contains', '-t', '120000') -Window $hwnd
        Invoke-Ui @('wait-for', 'StatusText', '--value', 'Skipped', '--contains', '-t', '3000') -Window $hwnd
        if ($Target -eq 'local' -and (Get-FileHash -LiteralPath $firstOutput).Hash -ne $originalHash) {
            throw 'The declined output was changed.'
        }
    }

    Test-UI 'Final screenshot delivered' { Save-Screenshot '03-final.png' }
} catch {
    $results.Add(@{ name = 'Target setup / test execution'; status = 'FAIL'; detail = "$_" })
} finally {
    try {
        if ($uiStarted) {
            if ($Target -eq 'local' -and $AppPid -gt 0) {
                Invoke-Ui @('invoke', 'Close') -Window $hwnd
            }
            Invoke-WinAppChecked (@('ui', 'yield') + $ScopeArgs) | Out-Null
        }
    } catch {
        $results.Add(@{ name = 'Release UI workflow cleanup'; status = 'FAIL'; detail = "$_" })
    } finally {
        if (Test-Path -LiteralPath $sourceCopyHost) {
            Remove-Item -LiteralPath $sourceCopyHost -Force
        }
        if (Test-Path -LiteralPath $secondSourceCopyHost) {
            Remove-Item -LiteralPath $secondSourceCopyHost -Force
        }
        if ($Target -eq 'local' -and $outputDirectory) {
            foreach ($name in @($uniqueName, "$uniqueName-second")) {
                $outputMarkdown = Join-Path $outputDirectory "$name.md"
                $outputAssets = Join-Path $outputDirectory "$name.assets"
                if (Test-Path -LiteralPath $outputMarkdown) {
                    Remove-Item -LiteralPath $outputMarkdown -Force
                }
                if (Test-Path -LiteralPath $outputAssets) {
                    Remove-Item -LiteralPath $outputAssets -Recurse -Force
                }
            }
        }
        $env:WINAPP_UI_WORKFLOW_ID = $previousWorkflowId
    }
}

$failed = @($results | Where-Object { $_.status -eq 'FAIL' }).Count
$report = [ordered]@{
    target = $Target
    appPid = $AppPid
    workflowId = $WorkflowId
    passed = $results.Count - $failed
    failed = $failed
    results = @($results.ToArray())
    screenshots = @($screenshots.ToArray())
}
$reportPath = Join-Path $ArtifactDirectory 'test-results.json'
$report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $reportPath -Encoding utf8
Write-Host "Passed: $($report.passed) | Failed: $failed | Results: $reportPath"
if ($failed) { exit 1 }
exit 0
