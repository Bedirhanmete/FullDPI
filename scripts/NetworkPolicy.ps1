param(
    [ValidateSet('Initialize','Apply','Cleanup','Startup')][string]$Action,
    [string]$StatePath,
    [string]$Executable,
    [bool]$Enabled = $false
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
if ($Action -eq 'Initialize') {
    $root = Join-Path $env:ProgramData 'FullDPI'
    if (Test-Path -LiteralPath $root) {
        if ((Get-Item -LiteralPath $root).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'State directory cannot be a link.' }
    } else { New-Item -ItemType Directory -Path $root | Out-Null }
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($sid in @('S-1-5-18','S-1-5-32-544')) {
        $identity = New-Object System.Security.Principal.SecurityIdentifier($sid)
        $rule = New-Object System.Security.AccessControl.FileSystemAccessRule($identity,'FullControl','ContainerInherit,ObjectInherit','None','Allow')
        $acl.AddAccessRule($rule)
    }
    $acl.SetOwner((New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-544')))
    Set-Acl -LiteralPath $root -AclObject $acl
    return
}
if ($Action -eq 'Startup') {
    $name = 'FullDPI'
    if ($Enabled) {
        $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
        $taskAction = New-ScheduledTaskAction -Execute $Executable -Argument '--startup'
        $trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
        $trigger.Delay = 'PT10S'  # let the network stack come up after logon
        $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
        $settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -StartWhenAvailable
        Register-ScheduledTask -TaskName $name -Action $taskAction -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
    } elseif (Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue) {
        Unregister-ScheduledTask -TaskName $name -Confirm:$false
    }
    return
}
if (!(Test-Path -LiteralPath $StatePath)) { return }
$state = Get-Content -LiteralPath $StatePath -Raw | ConvertFrom-Json
if ($state.Tag -notmatch '^FullDPI-[a-f0-9]{32}$') { throw 'Invalid policy owner.' }
if ($Action -eq 'Apply') {
    Get-DnsClientNrptRule | Where-Object { $_.Comment -match '^FullDPI-[a-f0-9]{32}$' } | Remove-DnsClientNrptRule -Force
    # Never silently override enterprise/VPN/local namespace policy.
    if (@(Get-DnsClientNrptPolicy -Effective).Count -gt 0 -or @(Get-DnsClientNrptRule).Count -gt 0) {
        throw 'Mevcut NRPT/VPN/kurum ilkesi bulundu. Çakışmayı gidermeden bağlanılamaz.'
    }
    foreach ($domain in $state.Domains) {
        # The worker forwards only these namespaces through the selected encrypted resolver.
        Add-DnsClientNrptRule -Namespace @($domain, ".$domain") -NameServers '127.0.0.1' -Comment $state.Tag -DisplayName $state.Tag | Out-Null
    }
} else {
    Get-DnsClientNrptRule | Where-Object { $_.Comment -eq $state.Tag -or $_.Comment -match '^FullDPI-[a-f0-9]{32}$' } | Remove-DnsClientNrptRule -Force
    # Stop only newly created drivers whose exact binary belongs to this installation.
    $driverPath = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'engine\WinDivert64.sys'))
    $drivers = @(try { Get-CimInstance Win32_SystemDriver | Where-Object { $_.Name -like 'WinDivert*' } } catch { @() })
    foreach ($driver in $drivers) {
        $path = $driver.PathName.Trim('"') -replace '^\\\?\?\\', ''
        if ($driver.Name -notin $state.PreexistingDrivers -and $path -ieq $driverPath) {
            & "$env:SystemRoot\System32\sc.exe" stop $driver.Name | Out-Null
            if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -notin @(1052, 1060, 1061, 1062)) { throw "Driver stop failed: $($driver.Name) ($LASTEXITCODE)" }
            for ($w = 0; $w -lt 25; $w++) {
                $svc = Get-Service -Name $driver.Name -ErrorAction SilentlyContinue
                if (!$svc -or $svc.Status -eq 'Stopped') { break }
                Start-Sleep -Milliseconds 100
            }
            & "$env:SystemRoot\System32\sc.exe" delete $driver.Name | Out-Null
            if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -notin @(1060, 1072)) { throw 'Driver delete failed.' }
        }
    }
}
& "$env:SystemRoot\System32\ipconfig.exe" /flushdns | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'DNS cache flush failed.' }
