# Local development builds only. Run after packaging a trusted x64 build.
[CmdletBinding()]
param([ValidateRange(1,100)][int]$Samples=10)
$ErrorActionPreference='Stop'
$cli=Join-Path $PSScriptRoot '../artifacts/win-x64/cli/WinSteady.Cli.exe'
if(!(Test-Path -LiteralPath $cli -PathType Leaf)){throw 'Build the local x64 package first.'}
if(!('WinSteadyProcessIo' -as [type])){
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class WinSteadyProcessIo {
    [StructLayout(LayoutKind.Sequential)]
    public struct Counters {
        public ulong Reads, Writes, Other, ReadBytes, WriteBytes, OtherBytes;
    }
    [DllImport("kernel32.dll", SetLastError=true)]
    public static extern bool GetProcessIoCounters(IntPtr process, out Counters counters);
}
'@
}
for($i=1;$i -le $Samples;$i++){
    $process=New-Object Diagnostics.Process
    try {
        $process.StartInfo.FileName=(Get-Item -LiteralPath $cli).FullName
        $process.StartInfo.Arguments='--json capabilities'
        $process.StartInfo.UseShellExecute=$false
        $process.StartInfo.CreateNoWindow=$true
        $process.StartInfo.RedirectStandardOutput=$true
        $peak=0L
        $handles=0
        $timer=[Diagnostics.Stopwatch]::StartNew()
        if(!$process.Start()){throw 'CLI start failed'}
        $handle=$process.Handle
        $output=$process.StandardOutput.ReadToEndAsync()
        while(!$process.WaitForExit(5)){
            $process.Refresh()
            try {
                $peak=[Math]::Max($peak,$process.PeakWorkingSet64)
                $handles=[Math]::Max($handles,$process.HandleCount)
            } catch [InvalidOperationException] { if(!$process.HasExited){throw} }
            if($timer.Elapsed.TotalSeconds -gt 30){throw 'CLI did not exit within 30 seconds'}
        }
        $timer.Stop()
        $cap=($output.GetAwaiter().GetResult() | ConvertFrom-Json).Data
        if($process.ExitCode -ne 0 -or $cap.Product -ne 'WinSteady' -or $cap.Installed){throw 'Expected portable CLI'}
        $io=New-Object WinSteadyProcessIo+Counters
        if(![WinSteadyProcessIo]::GetProcessIoCounters($handle,[ref]$io)){throw 'Missing process I/O counters'}
        [pscustomobject]@{
            Sample=$i
            Profile=$cap.Profile
            WallMs=$timer.ElapsedMilliseconds
            CpuMs=$process.TotalProcessorTime.TotalMilliseconds
            SampledPeakMiB=[Math]::Round($peak/1MB,2)
            SampledHandles=$handles
            ReadBytes=$io.ReadBytes
            WriteBytes=$io.WriteBytes
        }
    } finally { $process.Dispose() }
}
