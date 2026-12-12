# Tells Windows that Marquee plays video files, for the current user (no administrator rights):
# Marquee then shows under "Open with" and in Settings > Apps > Default apps. Nothing is taken over;
# which app opens a type by default stays your choice. tools/install.ps1 runs this, and uninstall.ps1
# runs it with -Remove. Give -Exe to register another build, such as a Debug one.
#
# Windows PowerShell 5.1 runs this on uninstall, so it stays ASCII and avoids PowerShell 7 syntax.
param(
    [string]$Exe = (Join-Path $env:LOCALAPPDATA 'Programs\Marquee\Marquee.exe'),
    [switch]$Remove
)
$ErrorActionPreference = 'Stop'

# Each extension, and what Explorer calls the type once Marquee is its default app.
$types = [ordered]@{
    '.mkv'  = 'Matroska video'
    '.mk3d' = 'Matroska 3D video'
    '.mp4'  = 'MPEG-4 video'
    '.m4v'  = 'MPEG-4 video'
    '.mov'  = 'QuickTime movie'
    '.avi'  = 'AVI video'
    '.ts'   = 'MPEG transport stream'
    '.m2ts' = 'Blu-ray video'
    '.mts'  = 'AVCHD video'
    '.webm' = 'WebM video'
    '.wmv'  = 'Windows Media video'
    '.mpg'  = 'MPEG video'
    '.mpeg' = 'MPEG video'
}

$hkcu = [Microsoft.Win32.Registry]::CurrentUser
$classes = 'Software\Classes'
$application = "$classes\Applications\Marquee.exe"
$capabilities = 'Software\Marquee\Capabilities'

function Set-Value([string]$Key, [string]$Name, [string]$Value) {
    $k = $hkcu.CreateSubKey($Key)
    try { $k.SetValue($Name, $Value) } finally { $k.Dispose() }
}

function Remove-EmptyKey([string]$Key) {
    $k = $hkcu.OpenSubKey($Key)
    if (-not $k) { return }
    $empty = $k.ValueCount -eq 0 -and $k.SubKeyCount -eq 0
    $k.Dispose()
    if ($empty) { $hkcu.DeleteSubKey($Key, $false) }
}

# Removes what an earlier run registered, as the registry lists it, so a type this script no longer
# names goes too. Other apps' entries under the same extensions are left alone.
function Remove-Registration {
    $associations = $hkcu.OpenSubKey("$capabilities\FileAssociations")
    if ($associations) {
        foreach ($extension in $associations.GetValueNames()) {
            $progId = [string]$associations.GetValue($extension)
            if ($progId -notmatch '^Marquee\.\w+$' -or $extension -notmatch '^\.\w+$') { continue }
            $hkcu.DeleteSubKeyTree("$classes\$progId", $false)
            $openWith = $hkcu.OpenSubKey("$classes\$extension\OpenWithProgids", $true)
            if ($openWith) {
                $openWith.DeleteValue($progId, $false)
                $openWith.Dispose()
            }
            Remove-EmptyKey "$classes\$extension\OpenWithProgids"
            Remove-EmptyKey "$classes\$extension"
        }
        $associations.Dispose()
    }

    $hkcu.DeleteSubKeyTree($application, $false)
    $hkcu.DeleteSubKeyTree($capabilities, $false)
    Remove-EmptyKey 'Software\Marquee'
    $registered = $hkcu.OpenSubKey('Software\RegisteredApplications', $true)
    if ($registered) {
        $registered.DeleteValue('Marquee', $false)
        $registered.Dispose()
    }
}

Remove-Registration
if (-not $Remove) {
    $Exe = (Resolve-Path $Exe).Path
    $command = "`"$Exe`" `"%1`""

    # "Open with" lists an app by its executable's name.
    Set-Value $application 'FriendlyAppName' 'Marquee'
    Set-Value "$application\shell\open\command" '' $command

    # Default apps lists what the app declares it can open.
    Set-Value $capabilities 'ApplicationName' 'Marquee'
    Set-Value $capabilities 'ApplicationDescription' 'Plays Plex libraries and local files, with Dolby Vision and Dolby Atmos.'
    Set-Value 'Software\RegisteredApplications' 'Marquee' $capabilities

    foreach ($extension in $types.Keys) {
        $progId = 'Marquee' + $extension
        Set-Value "$classes\$progId" '' $types[$extension]
        Set-Value "$classes\$progId\DefaultIcon" '' "`"$Exe`",0"
        Set-Value "$classes\$progId\shell\open\command" '' $command
        Set-Value "$classes\$extension\OpenWithProgids" $progId ''
        Set-Value "$application\SupportedTypes" $extension ''
        Set-Value "$capabilities\FileAssociations" $extension $progId
    }
}

# Explorer caches associations until it's told they changed.
Add-Type -Namespace Marquee -Name Shell -MemberDefinition '[DllImport("shell32.dll")] public static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);'
[Marquee.Shell]::SHChangeNotify(0x08000000, 0, [IntPtr]::Zero, [IntPtr]::Zero)

if ($Remove) {
    Write-Host 'Marquee is no longer registered for video files.'
} else {
    Write-Host "Registered Marquee for $($types.Count) video file types: it's under `"Open with`"."
}
