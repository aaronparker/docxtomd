param([Parameter(Mandatory)][int]$AppPid)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$previousWorkflow = $env:WINAPP_UI_WORKFLOW_ID
$env:WINAPP_UI_WORKFLOW_ID = [guid]::NewGuid().ToString('N')
$window = [System.Windows.Automation.AutomationElement]::FromHandle((Get-Process -Id $AppPid).MainWindowHandle)
$pattern = $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
$initialState = $pattern.Current.WindowVisualState
$failures = [Collections.Generic.List[string]]::new()

function Ui([string[]]$Arguments) {
    $output = @(& winapp ui @Arguments -a $AppPid)
    if ($LASTEXITCODE -ne 0) { throw ($output -join "`n") }
    $output
}

try {
    foreach ($state in @('Normal', 'Maximized')) {
        $expectedState = [System.Windows.Automation.WindowVisualState]$state
        $pattern.SetWindowVisualState($expectedState)
        Start-Sleep -Milliseconds 500
        foreach ($button in @('PreviousMatchButton', 'NextMatchButton')) {
            Ui @('wait-for', $button, '-p', 'IsEnabled', '--value', 'True', '-t', '3000') | Out-Null
            for ($attempt = 1; $attempt -le 3; $attempt++) {
                Ui @('click', $button, '--double') | Out-Null
                Start-Sleep -Milliseconds 250
                $actualState = $pattern.Current.WindowVisualState
                Write-Output "${button} ($state, attempt ${attempt}): $actualState"
                if ($actualState -ne $expectedState) {
                    $failures.Add("$button changed window state from $expectedState to $actualState")
                    $pattern.SetWindowVisualState($expectedState)
                    Start-Sleep -Milliseconds 500
                }
            }
        }
    }
} finally {
    $pattern.SetWindowVisualState($initialState)
    try { & winapp ui yield | Out-Null }
    finally { $env:WINAPP_UI_WORKFLOW_ID = $previousWorkflow }
}
if ($failures.Count) { throw ($failures -join '; ') }
Write-Output 'PASS: Both search buttons preserve normal and maximized window states on repeated double-clicks.'
