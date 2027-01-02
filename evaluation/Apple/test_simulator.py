"""Check the shared simulator guard without starting CoreSimulator."""
import signal
import sys
import tempfile
import unittest
from unittest.mock import call, patch

if __package__:
    from . import run_app
else:
    import run_app


@unittest.skipUnless(sys.platform == "darwin", "Apple simulator launcher")
class SimulatorGuard(unittest.TestCase):
    def setUp(self):
        def replace(owner, key, **kwargs):
            change = patch.object(owner, key, **kwargs)
            self.addCleanup(change.stop)
            return change.start()

        runtime = dict(identifier="runtime", name="test", buildversion="1")
        model = dict(identifier="model", name="Watch")
        # Exercise real flock and re-entry without sharing the lock of a
        # running device test. All simulator operations below are mocked.
        guard = tempfile.NamedTemporaryFile()
        self.addCleanup(guard.close)
        replace(run_app, "__file__", new=guard.name)
        replace(run_app, "print", create=True)
        self.choose = replace(run_app, "choose", return_value=(runtime, model))
        self.active = replace(run_app, "active", side_effect=[[], ["test-id"], []])
        self.sim = replace(run_app, "sim", return_value="test-id")
        self.stop = replace(run_app.subprocess, "run")

    def test_second_launcher_cannot_enter_between_check_and_boot(self):
        # Re-enter before the first launcher even calls 'simctl create'.
        def choose(*args):
            self.choose.side_effect = None
            with self.assertRaisesRegex(RuntimeError, "Another WindAOT"):
                with run_app.simulator(8, "x64", None, None):
                    self.fail("Second launcher entered")
            return self.choose.return_value

        self.choose.side_effect = choose
        with run_app.simulator(9, "arm64", None, None) as device:
            self.assertEqual(device, "test-id")
        self.choose.assert_called_once()
        self.assertEqual(self.sim.call_args_list[-1], call("delete", "test-id"))

    def test_existing_simulator_is_never_touched(self):
        self.active.side_effect = [["other"]]
        with self.assertRaisesRegex(RuntimeError, "Close existing simulators"):
            with run_app.simulator(9, "arm64", None, None):
                self.fail("Unexpected boot")
        self.sim.assert_not_called()
        self.stop.assert_not_called()

    def test_interrupted_test_shuts_down_deletes_and_releases_lock(self):
        old = signal.signal(signal.SIGTERM, signal.SIG_DFL)
        self.addCleanup(signal.signal, signal.SIGTERM, old)
        with self.assertRaises(KeyboardInterrupt):
            with run_app.simulator(9, "arm64", None, None):
                handler = signal.getsignal(signal.SIGTERM)
                self.assertIs(handler, signal.default_int_handler)
                handler(signal.SIGTERM, None)
        self.stop.assert_called_once_with([*run_app.SIM, "shutdown", "test-id"], timeout=45, check=False)
        self.sim.assert_called_with("delete", "test-id")
        self.assertEqual(signal.getsignal(signal.SIGTERM), signal.SIG_DFL)
        self.active.side_effect = [[], ["test-id"], []]
        with run_app.simulator(8, "x64", None, None) as device:
            self.assertEqual(device, "test-id")


if __name__ == "__main__":
    unittest.main()
