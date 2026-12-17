param([string]$ApplicationPath = (Join-Path $PSScriptRoot '..\runtime\mknkLaptopFanChecker.exe'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -Name OverlayMouse -Namespace Tests -MemberDefinition @'
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    public static extern IntPtr SendMessage(IntPtr window, int message, IntPtr buttons, IntPtr point);
'@

# Exercise the built overlay without starting monitoring or touching the user's settings.
$app = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $ApplicationPath).Path)
$type = $app.GetType('Mknk.LaptopFanChecker.MainForm+MetricOverlayForm', $true)
$area = [Drawing.Rectangle]::new(0, 0, 1280, 720)
foreach ($column in 0..3) {
    foreach ($part in 'background', 0, 1, 2) {
        $overlay = [Activator]::CreateInstance($type, @([Drawing.SystemFonts]::DefaultFont, $area, $null))
        try {
            $overlay.add_FormClosed({ $this.Tag = $_.CloseReason })
            [void]$overlay.Handle
            $card = $overlay.Controls[0].GetControlFromPosition($column, 0)
            $target = if ($part -eq 'background') { $card } else { $card.Controls[$part] }
            $handle = $target.Handle
            [void][Tests.OverlayMouse]::SendMessage($handle, 0x0204, 2, 0) # WM_RBUTTONDOWN
            [void][Tests.OverlayMouse]::SendMessage($handle, 0x0205, 0, 0) # WM_RBUTTONUP
            if ($overlay.Tag -ne [Windows.Forms.CloseReason]::UserClosing) {
                throw "One right click did not return from overlay card $column, part $part"
            }
        } finally {
            $overlay.Dispose()
        }
    }
}
Write-Host 'PASS: one right click closes the overlay on all 4 card backgrounds and 12 labels'
