param(
    [Parameter(Mandatory)][string]$Serial,
    [string]$Sdk = $env:ANDROID_HOME,
    [string]$JavaSdk = $env:JAVA_HOME
)
$ErrorActionPreference = 'Stop'
if (!$Sdk) { throw 'Set ANDROID_HOME or specify -Sdk.' }
$adb = Join-Path $Sdk 'platform-tools/adb'
if ($IsWindows -or $env:OS -eq 'Windows_NT') { $adb += '.exe' }
$device = @('-s', $Serial)
$emulator = & $adb @device shell getprop ro.kernel.qemu
if ($LASTEXITCODE -ne 0 -or "$emulator".Trim() -ne '1') { throw "Expected a running emulator at $Serial." }
$project = Join-Path $PSScriptRoot 'AndroidBridge.csproj'
$props = @("-p:AndroidSdkDirectory=$Sdk", '-p:EmbedAssembliesIntoApk=true')
if ($JavaSdk) { $props += "-p:JavaSdkDirectory=$JavaSdk" }
dotnet build $project -c Debug @props
if ($LASTEXITCODE) { throw 'Android build failed.' }
$apk = Join-Path $PSScriptRoot 'bin/Debug/net10.0-android/org.tryphotino.androidbridge-Signed.apk'
& $adb @device install -r $apk
if ($LASTEXITCODE) { throw 'APK installation failed.' }
$runId = [guid]::NewGuid().ToString()
& $adb @device shell am start -S -W -n 'org.tryphotino.androidbridge/.MainActivity' --es photino.run $runId
if ($LASTEXITCODE) { throw 'Activity launch failed.' }
$deadline = (Get-Date).AddSeconds(90)
do {
    $log = & $adb @device logcat -d -s 'PhotinoSmoke:I' '*:S'
    if ($LASTEXITCODE) { throw 'Could not read emulator log.' }
    $result = $log | Select-String -SimpleMatch $runId | Select-Object -Last 1
    if ($result) {
        if ($result.Line.Contains("PASS $runId ")) { Write-Output $result.Line; return }
        throw $result.Line
    }
    Start-Sleep -Seconds 1
} until ((Get-Date) -ge $deadline)
throw "Timed out waiting for the bridge result for run $runId."
