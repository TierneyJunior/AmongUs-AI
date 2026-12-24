"""Exercise packaged setup with temporary records. Never open a game or edit the real profile."""
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'successor/private_alpha'))
import safe_copy as copy
import start_private as launch
sys.path.insert(0, str(Path(__file__).resolve().parent))
import stage


class Setup(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory(prefix='ehr-check-')
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.kit = self.root / 'Kit'
        self.game = self.root / 'Game'
        self.session = self.root / 'Sessions' / str(uuid4())
        self.session.mkdir(parents=True)
        self.owner = self.root / 'active-helper.json'
        self.helper = self.game / copy.PLUGIN
        self.helper.parent.mkdir(parents=True)
        self.archived = self.session / 'retired-helper.bin'
        local = self.kit / 'build/helper' / copy.HELPER
        local.parent.mkdir(parents=True)
        local.write_bytes(b'synthetic-helper')
        self.expected = copy.digest(local)
        copy.save(self.kit / 'kit.json', dict(files={'build/helper/' + copy.HELPER: self.expected}))
        self.plan = dict(release=copy.SPEC, kit=copy.digest(self.kit / 'kit.json'), run_id=self.session.name,
                         privateLocal=True, publicReleaseAdmitted=False, build=dict(helper=self.expected.upper()))
        copy.save(self.session / 'plan.json', self.plan)
        for mod in (copy, launch):
            context = patch.multiple(mod, KIT=self.kit, GAME=self.game, TASKS=self.session.parent, OWNER=self.owner)
            context.start()
            self.addCleanup(context.stop)
        context = patch.object(copy, 'ROOT', self.root)
        context.start()
        self.addCleanup(context.stop)
        copy.stage(self.session, self.session.name)

    def replace(self, path, **changes):
        import json
        doc = copy.read(path)
        doc.update(changes)
        path.write_text(json.dumps(doc), encoding='utf8')

    def unchanged(self):
        before = stage.inventory(stage.read_files(self.root))
        with self.assertRaises(copy.SetupProblem):
            copy.recover()
        self.assertEqual(before, stage.inventory(stage.read_files(self.root)))

    def test_verified_recovery_once(self):
        self.assertTrue(copy.recover())
        self.assertFalse(copy.recover())
        self.assertFalse(self.owner.exists())
        self.assertEqual(copy.digest(self.archived), self.expected)
        self.assertEqual(copy.read(self.session / 'helper.json')['kit'], self.plan['kit'])

    def test_interrupted_archive(self):
        self.helper.rename(self.archived)
        self.assertTrue(copy.recover())
        self.assertFalse(self.owner.exists())

    def test_changed_archive(self):
        self.helper.rename(self.archived)
        self.archived.write_bytes(b'different')
        self.unchanged()

    def test_changed_helper(self):
        self.helper.write_bytes(b'different')
        self.unchanged()

    def test_wrong_release(self):
        self.replace(self.owner, release='wrong')
        self.unchanged()

    def test_wrong_kit(self):
        self.replace(self.owner, kit='0' * 64)
        self.unchanged()

    def test_wrong_plan(self):
        self.replace(self.session / 'plan.json', run_id=str(uuid4()))
        self.unchanged()

    def test_no_owner(self):
        self.owner.rename(self.root / 'unidentified.json')
        self.unchanged()

    def test_existing_receipt(self):
        copy.save(self.session / 'helper.json', dict(previous=True))
        self.unchanged()

    def test_started_but_missing(self):
        self.helper.rename(self.root / 'unidentified-helper.bin')
        copy.save(self.session / 'active.json', dict(pid=999))
        self.unchanged()

    def test_launch_guard(self):
        with patch.object(launch, 'preflight', side_effect=copy.SetupProblem('busy')):
            with self.assertRaisesRegex(copy.SetupProblem, 'busy'):
                launch.ready(None, 60, 'off', False, lambda _: None, {})
        self.assertTrue(self.owner.exists())
        self.assertEqual(copy.digest(self.helper), self.expected)

    def test_backup_reports_exit_without_command(self):
        path = self.session / 'private name.reg'
        result = copy.subprocess.CompletedProcess([], 1, stderr=b'Example Windows detail\r\n')
        with patch.object(copy.subprocess, 'run', return_value=result) as run:
            with self.assertRaises(copy.SetupProblem) as caught:
                copy.export_preferences(path)
        self.assertEqual(str(caught.exception),
                         'Windows settings backup failed (reg.exe exit 1). No game started.\nExample Windows detail')
        self.assertEqual(run.call_args.args[0][1:], ['export', 'HKCU\\' + copy.REGISTRY, str(path)])
        self.assertEqual(run.call_args.kwargs['timeout'], 12)

    def test_backup_requires_output(self):
        path = self.session / 'empty.reg'
        with patch.object(copy.subprocess, 'run', return_value=copy.subprocess.CompletedProcess([], 0)):
            with self.assertRaisesRegex(copy.SetupProblem, 'no settings backup'):
                copy.export_preferences(path)
            path.touch()
            with self.assertRaisesRegex(copy.SetupProblem, 'no settings backup'):
                copy.export_preferences(path)
            path.write_bytes(b'fixture')
            self.assertEqual(copy.export_preferences(path), copy.digest(path))

    def test_failed_export_stops_before_launch(self):
        for failure, reason in ((copy.subprocess.TimeoutExpired(['private'], 12), 'timed out'),
                                (PermissionError(13, 'private'), 'could not start')):
            with self.subTest(reason=reason), patch.object(copy.subprocess, 'run', side_effect=failure):
                with self.assertRaisesRegex(copy.SetupProblem, reason) as caught:
                    copy.export_preferences(self.session / 'private name.reg')
                self.assertNotIn('private', str(caught.exception))

    def test_new_game_appeared(self):
        with patch.object(launch, 'preflight', return_value={}), patch.object(copy, 'check_game'), \
                patch.object(launch, 'idle', side_effect=copy.SetupProblem('game')):
            with self.assertRaisesRegex(copy.SetupProblem, 'game'):
                launch.ready(None, 60, 'off', False, lambda _: None, {})
        self.assertTrue(self.owner.exists())
        self.assertEqual(copy.digest(self.helper), self.expected)

    def test_verified_launch(self):
        with patch.object(launch, 'preflight', return_value={}), patch.object(copy, 'check_game') as check, \
                patch.object(launch, 'idle', return_value={}), patch.object(copy, 'backup', return_value=0):
            host, model = launch.ready(None, 60, 'off', False, lambda _: None, {})
        self.assertFalse(self.owner.exists())
        self.assertTrue(self.archived.exists())
        self.assertEqual((host.seconds, model, check.call_count), (3480, 'off', 2))
        self.assertEqual(copy.read(host.folder / 'plan.json')['kit'], self.plan['kit'])

    def test_package_policy(self):
        for name, body in [('game.exe', b'MZ'), ('../elsewhere.py', b''), ('data.py', b'\x00'),
                           ('example.json', b'C:' + bytes([92]) + b'Users' + bytes([92]) + b'example'),
                           ('private.log', b''), ('.github/workflows/trigger.yml', b'')]:
            with self.subTest(name=name), self.assertRaises(ValueError):
                stage.screen(name, body)

    def test_strict_zip_inventory(self):
        import zipfile
        z = self.root / 'sample.zip'
        with zipfile.ZipFile(z, 'x') as out:
            out.writestr('PLAY.cmd', b'1')
            out.writestr('play.CMD', b'2')
        with self.assertRaises(ValueError):
            stage.contents(z)


if __name__ == '__main__':
    unittest.main()
