"""Static boundary checks for the typed source-replay sidecar, never live enablement."""
from pathlib import Path
import unittest
import xml.etree.ElementTree as ET
import sys

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'tools'))
import private_test_bundle as bundle


class ConnectedRuntimeBoundaryTests(unittest.TestCase):
    def test_net8_sidecar_does_not_enter_net6_bridge(self):
        sidecar = ET.parse(ROOT / 'tools/headless_runtime_host/HeadlessRuntimeHost.csproj').getroot()
        self.assertEqual(sidecar.findtext('.//TargetFramework'), 'net8.0')
        self.assertEqual(sidecar.findtext('.//AssemblyName'), 'HeadlessRuntimeHost')
        self.assertEqual(sidecar.findtext('.//RestoreLockedMode'), 'true')
        bridge = (ROOT / 'bridge/EHR-AIBridge.csproj').read_text()
        self.assertIn('net6.0', bridge)
        self.assertNotIn('headless_runtime_host', bridge)
        self.assertNotIn('LightweightTransport', bridge)

    def test_fixed_modes_and_no_live_factory_or_raw_wire_ipc(self):
        program = (ROOT / 'tools/headless_runtime_host/Program.cs').read_text()
        self.assertLess(program.index('if(args.Length!=1'), program.index('ClientDatagramTransport.Factory='))
        self.assertLess(program.index('ClientDatagramTransport.Factory='), program.index('new(run,instance'))
        self.assertIn('--synthetic-replay-only', program)
        self.assertNotIn('CreateForExperimentalLanProbe', program)
        self.assertNotIn('CreateClient(', program)
        self.assertNotIn('GetEnvironmentVariable', program)
        for forbidden in ('hostStart', 'shell', 'endpoint', 'raw_packet'):
            self.assertNotIn('case "' + forbidden + '"', program)
        source = (ROOT / 'tools/headless_runtime_host/ReplaySource.cs').read_text()
        self.assertNotIn('new Socket(', source)
        self.assertNotIn('new UdpClient(', source)
        self.assertIn('Channel.CreateBounded<byte[]>(64)', source)

    def test_unchanged_probe_constants_and_exact_friend(self):
        contracts = (ROOT / 'tools/lightweight_transport/TransportContracts.cs').read_text()
        for literal in ('MaxAdmissionAttempts = 8', 'TimeSpan.FromSeconds(15)',
                        'TimeSpan.FromMilliseconds(100)', 'MaxApplicationBytes = 1100'):
            self.assertIn(literal, contracts)
        project = ET.parse(ROOT / 'third_party/impostor-hazel/Hazel/Hazel.csproj').getroot()
        self.assertEqual([e.text for e in project.findall('.//_Parameter1')],
                         ['Hazel.ClientLifecycle.Tests', 'HeadlessRuntimeHost'])
        for path in ('tools/lightweight_transport/TransportContracts.cs',
                     'tools/lightweight_transport_hazel/DisabledHazelTransport.cs'):
            self.assertIn('public const bool SupportsLiveConnections = false;', (ROOT/path).read_text())

    def test_ipc_subject_only_and_original_bootstrap_send_receipt(self):
        actor = (ROOT / 'tools/headless_runtime_host/ParticipantActor.cs').read_text()
        self.assertIn('ReferenceEquals(readyReturnedEpoch,candidate.BootstrapEpoch)', actor)
        self.assertIn('current.Context!=context', actor)
        self.assertIn('current.Reference!=reference', actor)
        self.assertIn('await source.Completion', actor)
        self.assertIn('TimeSpan.FromSeconds(10)', actor)
        self.assertNotIn('BufferHostStart', actor)
        self.assertNotIn('TryQueueOwnedTransformFixture', actor)
        self.assertNotIn('InfoOwner', actor)
        self.assertNotIn('OwnActorObservation', actor)
        supervisor = (ROOT / 'bot/headless_supervisor.py').read_text()
        self.assertIn('shell=False', supervisor)
        self.assertNotIn('session_arguments(', supervisor)
        self.assertNotIn('CompatibleBridge', supervisor)

    def test_connected_sources_are_fixed_inventory_and_gated(self):
        paths = (
            'bot/headless_supervisor.py', 'bot/peer_sidecar_contract.py', 'bot/test_headless_supervisor.py',
            'tools/headless_runtime_host/HeadlessRuntimeHost.csproj',
            'tools/headless_runtime_host/Program.cs', 'tools/headless_runtime_host/ParticipantActor.cs',
            'tools/headless_runtime_host/ReplaySource.cs', 'tools/headless_runtime_host/SelfTests.cs',
            'tools/headless_runtime_host/packages.lock.json',
            'tools/headless_runtime_host/test_source_safety.py',
            'tools/lightweight_peer/ParticipantBootstrap.cs',
            'tools/lightweight_peer/ParticipantBootstrapPayloads.cs',
        )
        for path in paths:
            self.assertEqual(bundle.SOURCE_FILES.count(path), 1, path)
        for leaf in ('bin', 'obj', '__pycache__'):
            self.assertIn('tools/headless_runtime_host/' + leaf, bundle.OMITTED_DIRS)
        self.assertNotIn('tools/headless_runtime_host', bundle.OMITTED_DIRS)
        self.assertNotIn('tools/headless_runtime_host/arbitrary', bundle.OMITTED_DIRS)
        self.assertEqual(bundle.SOURCE_FILES, tuple(sorted(bundle.SOURCE_FILES)))
        workflow = (ROOT / '.github/workflows/build.yml').read_text()
        self.assertIn('HEADLESS_TEST_DOTNET', workflow)
        self.assertIn('tools/headless_runtime_host/test_source_safety.py', workflow)
        self.assertIn('--self-test', workflow)


if __name__ == '__main__':
    unittest.main()
