"""Agent discovery regression tests: harmless .NET fixtures, no agent or simulator."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import time
import unittest

from test_controller import workspace_temporary, cleanup_workspace

REPO = Path(__file__).resolve().parents[2]


@unittest.skipUnless(os.name == "nt" and shutil.which("pwsh") and shutil.which("dotnet"), "Windows/.NET/PowerShell required")
class AgentProcessInspectionTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temporary = workspace_temporary()
        cls.root = Path(cls.temporary.name)
        project = cls.root / "Fixture.csproj"
        project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
            '<TargetFramework>net8.0</TargetFramework><AssemblyName>RansomwareDefense.Agent</AssemblyName>'
            '</PropertyGroup></Project>', encoding="utf-8")
        (cls.root / "Program.cs").write_text('System.IO.File.WriteAllText(args[0], "ready"); System.Threading.Thread.Sleep(60000);', encoding="utf-8")
        build = subprocess.run([shutil.which("dotnet"), "build", str(project), "--disable-build-servers", "--nologo"],
            capture_output=True, encoding="utf-8", timeout=60)
        if build.returncode:
            cleanup_workspace(cls.temporary)
            raise RuntimeError(build.stdout + build.stderr)
        cls.assembly = cls.root / "bin/Debug/net8.0/RansomwareDefense.Agent.dll"
        ordinary = cls.assembly.parent / "ordinary"
        ordinary.mkdir()
        for suffix in (".dll", ".runtimeconfig.json", ".deps.json"):
            shutil.copyfile(cls.assembly.parent / ("RansomwareDefense.Agent" + suffix), ordinary / ("OrdinaryFixture" + suffix))
        cls.ordinary = ordinary / "OrdinaryFixture.dll"
        cls.driver = cls.root / "inspect.ps1"
        cls.driver.write_text(r'''param($Helper, $Runner, $Case)
$ErrorActionPreference='Stop'
. $Helper
$ast=[System.Management.Automation.Language.Parser]::ParseFile($Runner,[ref]$null,[ref]$null)
$names=@('Get-AgentDetectionMethod','Get-AgentProcessDetections')
foreach ($function in $ast.FindAll({param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -in $names},$true)) { Invoke-Expression $function.Extent.Text }
function Get-CimInstance { throw 'Simulated WMI access denied' }
if ($Case -eq 'fallback') {
    function Get-AgentNativeProcesses { throw 'Native inspection unavailable' }
    function Get-CimInstance { [pscustomobject]@{Name='dotnet.exe';ProcessId=123456;CommandLine='dotnet C:\fixture\RansomwareDefense.Agent.dll'} }
}
if ($Case -eq 'denied') {
    function Get-AgentNativeProcesses { throw 'Candidate PID 123456 access denied' }
}
if ($Case -eq 'missing-command') {
    function Get-AgentNativeProcesses { throw 'Candidate PID 123456 access denied' }
    function Get-CimInstance { [pscustomobject]@{Name='dotnet.exe';ProcessId=123456;CommandLine=$null} }
}
if ($Case -eq 'classification') {
    $commands=@(
        'dotnet "C:\space path\RansomwareDefense.Agent.dll"',
        'dotnet run --project "C:\space path\RansomwareDefense.Agent.csproj"',
        'dotnet exec C:/fixture/RansomwareDefense.Agent.dll',
        'dotnet test agent-csharp/RansomwareDefense.Agent.Tests/RansomwareDefense.Agent.Tests.csproj',
        'dotnet build agent-csharp/RansomwareDefense.Agent/RansomwareDefense.Agent.csproj',
        'dotnet exec C:\sdk\vstest.console.dll C:\tests\RansomwareDefense.Agent.dll',
        'dotnet C:\fixture\OrdinaryFixture.dll --input C:\fixture\RansomwareDefense.Agent.dll'
    )
    ConvertTo-Json -InputObject @($commands | ForEach-Object { [bool](Get-AgentDetectionMethod dotnet $_) }) -Compress
    exit 0
}
if ($Case -in @('denied','missing-command')) {
    try { Get-AgentProcessDetections | Out-Null; throw 'UNSAFE_EMPTY_RESULT' }
    catch { if ($_.Exception.Message -notlike '*Nem ellenőrizhető*') { throw }; 'REJECTED'; exit 0 }
}
if ($Case -eq 'duplicate') {
    $RequireNewAgent=$true
    $StartAgent=$true
    function Start-MeasurementAgent { throw 'UNEXPECTED_START' }
    $check=$ast.Find({param($node) $node -is [System.Management.Automation.Language.CommandAst] -and $node.GetCommandName() -eq 'Invoke-Step' -and $node.CommandElements[1].Value -eq 'agent_check'},$true)
    try { & $check.CommandElements[2].ScriptBlock.GetScriptBlock(); throw 'UNSAFE_DUPLICATE_START' }
    catch { if ($_.Exception.Message -notlike 'Stop the running Agent before starting an isolated measurement*') { throw }; 'DUPLICATE_REJECTED'; exit 0 }
}
ConvertTo-Json -InputObject @(Get-AgentProcessDetections) -Compress
''', encoding="utf-8")

    @classmethod
    def tearDownClass(cls):
        cleanup_workspace(cls.temporary)

    def inspect(self, case="native", runner="run_measurement.ps1"):
        result = subprocess.run([shutil.which("pwsh"), "-NoProfile", "-File", str(self.driver),
            str(REPO / "scripts/agent_process_inspection.ps1"), str(REPO / "scripts" / runner), case],
            capture_output=True, encoding="utf-8", timeout=20)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        return result.stdout.strip()

    def start_fixture(self, assembly):
        marker = self.root / (str(time.monotonic_ns()) + ".ready")
        process = subprocess.Popen([shutil.which("dotnet"), str(assembly), str(marker), str(self.assembly)],
            stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
            creationflags=subprocess.CREATE_NO_WINDOW)
        self.addCleanup(self.stop_fixture, process)
        deadline = time.monotonic() + 10
        while not marker.exists() and time.monotonic() < deadline and process.poll() is None:
            time.sleep(.02)
        self.assertTrue(marker.exists(), "Harmless fixture did not start")
        return process

    @staticmethod
    def stop_fixture(process):
        if process.poll() is None:
            process.terminate()
            process.wait(timeout=10)

    def test_native_discovery_finds_dotnet_agent_when_wmi_is_denied_in_both_runners(self):
        process = self.start_fixture(self.assembly)
        for runner in ("run_measurement.ps1", "run_file_activity_holdout_collection.ps1"):
            with self.subTest(runner=runner):
                rows = json.loads(self.inspect(runner=runner))
                self.assertIn(process.pid, [row["ProcessId"] for row in rows])

    def test_other_dotnet_application_does_not_count_as_agent(self):
        process = self.start_fixture(self.ordinary)
        self.assertNotIn(process.pid, [row["ProcessId"] for row in json.loads(self.inspect())])

    def test_existing_agent_still_prevents_an_isolated_duplicate_start(self):
        self.start_fixture(self.assembly)
        self.assertEqual(self.inspect("duplicate"), "DUPLICATE_REJECTED")

    def test_cim_can_supply_a_compatibility_fallback(self):
        self.assertEqual(json.loads(self.inspect("fallback"))[0]["ProcessId"], 123456)

    def test_build_test_and_incidental_assembly_arguments_are_not_agents(self):
        self.assertEqual(json.loads(self.inspect("classification")), [True, True, True, False, False, False, False])

    def test_failed_or_incomplete_inspection_never_means_no_agent(self):
        for case in ("denied", "missing-command"):
            with self.subTest(case=case):
                self.assertEqual(self.inspect(case), "REJECTED")


if __name__ == "__main__":
    unittest.main()
