# Read-only agent discovery. WMI access is not required on supported Windows.
function Get-AgentDetectionMethod {
    param([string]$ProcessName, [string]$CommandLine)
    if ($ProcessName -eq 'RansomwareDefense.Agent') { return 'process_name' }
    if ($ProcessName -ne 'dotnet') { return $null }
    # Inspect the entry assembly/project, not incidental paths in build/test args.
    $tokens = @([regex]::Matches($CommandLine, '"([^"]*)"|([^\s"]+)') | ForEach-Object {
        if ($_.Groups[1].Success) { $_.Groups[1].Value } else { $_.Groups[2].Value }
    })
    if ($tokens.Count -lt 2) { return $null }
    $arguments = @($tokens | Select-Object -Skip 1)
    if ($arguments[0] -eq 'run') {
        for ($index = 1; $index -lt $arguments.Count; $index++) {
            $project = $null
            if ($arguments[$index] -in @('--project', '-p') -and $index + 1 -lt $arguments.Count) {
                $project = $arguments[$index + 1]
            } elseif ($arguments[$index] -like '--project=*') {
                $project = $arguments[$index].Substring(10)
            }
            if ($project) {
                $leaf = (($project -replace '\\', '/').TrimEnd('/') -split '/')[-1]
                if ($leaf -in @('RansomwareDefense.Agent.csproj', 'RansomwareDefense.Agent')) { return 'agent_csproj_command_line' }
            }
        }
        return $null
    }
    if ($arguments[0] -eq 'exec') { $arguments = @($arguments | Select-Object -Skip 1) }
    if ($arguments.Count -gt 0 -and (($arguments[0] -replace '\\', '/') -split '/')[-1] -eq 'RansomwareDefense.Agent.dll') {
        return 'dotnet_command_line'
    }
    return $null
}

function Initialize-AgentProcessReader {
    if ('RansomwareDefense.Measurements.NativeProcessReader' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace RansomwareDefense.Measurements
{
    public static class NativeProcessReader
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct UnicodeString
        {
            public ushort Length;
            public ushort MaximumLength;
            public IntPtr Buffer;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);
        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(IntPtr process, int informationClass,
            IntPtr information, uint length, out uint returnedLength);

        public static string ReadCommandLine(int processId)
        {
            // PROCESS_QUERY_LIMITED_INFORMATION; no debug privilege or VM access.
            var handle = OpenProcess(0x1000, false, processId);
            if (handle == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 87) return null; // Process exited after enumeration.
                throw new Win32Exception(error, "Nem olvasható a folyamat parancssora (PID " + processId + ").");
            }
            try
            {
                if (GetExitCodeProcess(handle, out uint exitCode) && exitCode != 259) return null;
                // ProcessCommandLineInformation (60), Windows 8.1 and later.
                uint length;
                int status = NtQueryInformationProcess(handle, 60, IntPtr.Zero, 0, out length);
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (length < Marshal.SizeOf<UnicodeString>() || length > 1024 * 1024)
                        throw new InvalidOperationException("Érvénytelen parancssor-válasz (PID " + processId + ", NTSTATUS 0x" + status.ToString("X8") + ").");
                    var buffer = Marshal.AllocHGlobal((int)length);
                    try
                    {
                        uint allocated = length;
                        status = NtQueryInformationProcess(handle, 60, buffer, allocated, out length);
                        if (status == unchecked((int)0xC0000004) || status == unchecked((int)0xC0000023)) continue;
                        if (status == unchecked((int)0xC000010A)) return null; // Terminating.
                        if (status < 0)
                            throw new InvalidOperationException("Nem olvasható a folyamat parancssora (PID " + processId + ", NTSTATUS 0x" + status.ToString("X8") + ").");
                        var command = Marshal.PtrToStructure<UnicodeString>(buffer);
                        if (command.Length == 0) return "";
                        long offset = command.Buffer.ToInt64() - buffer.ToInt64();
                        if (command.Length % 2 != 0 || offset < Marshal.SizeOf<UnicodeString>() || offset + command.Length > allocated)
                            throw new InvalidOperationException("Érvénytelen parancssor-puffer (PID " + processId + ").");
                        return Marshal.PtrToStringUni(command.Buffer, command.Length / 2);
                    }
                    finally { Marshal.FreeHGlobal(buffer); }
                }
                throw new InvalidOperationException("A folyamat parancssora nem olvasható stabilan (PID " + processId + ").");
            }
            finally { CloseHandle(handle); }
        }
    }
}
'@
}

function Get-AgentNativeProcesses {
    Initialize-AgentProcessReader
    $candidates = [System.Collections.Generic.List[object]]::new()
    foreach ($process in [Diagnostics.Process]::GetProcesses()) {
        try {
            $name = $process.ProcessName
            if ($name -notin @('dotnet', 'RansomwareDefense.Agent')) { continue }
            $commandLine = if ($name -eq 'dotnet') {
                [RansomwareDefense.Measurements.NativeProcessReader]::ReadCommandLine($process.Id)
            } else { '' }
            if ($name -eq 'dotnet' -and $null -eq $commandLine) { continue }
            if ($name -eq 'dotnet' -and [string]::IsNullOrWhiteSpace($commandLine)) {
                throw "A dotnet folyamat nem azonosítható (PID $($process.Id))."
            }
            $candidates.Add([pscustomobject]@{
                Name = "$name.exe"
                ProcessId = $process.Id
                CommandLine = $commandLine
            })
        } catch [System.InvalidOperationException] {
            # A process can exit between enumeration and reading its name.
            if (-not $process.HasExited) { throw }
        } finally { $process.Dispose() }
    }
    return $candidates.ToArray()
}

function Get-AgentProcessCandidates {
    try { return @(Get-AgentNativeProcesses) } catch { $nativeError = $_.Exception.Message }
    try {
        # Compatibility fallback, restricted to processes that can host the agent.
        $processes = @(Get-CimInstance Win32_Process -Filter "Name='dotnet.exe' OR Name='RansomwareDefense.Agent.exe'" -ErrorAction Stop)
        foreach ($process in $processes) {
            if ($process.Name -eq 'dotnet.exe' -and [string]::IsNullOrWhiteSpace([string]$process.CommandLine)) {
                throw "A dotnet folyamat nem azonosítható (PID $($process.ProcessId))."
            }
        }
        return $processes
    } catch {
        throw "Nem ellenőrizhető, hogy fut-e már agent; a mérés nem indult el. Közvetlen lekérdezés: $nativeError WMI: $($_.Exception.Message)"
    }
}
