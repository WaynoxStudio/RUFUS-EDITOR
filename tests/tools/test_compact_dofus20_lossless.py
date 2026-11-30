"""Lossless compaction contract; only temporary fixtures and mocked Windows calls.

No compact.exe, Library asset, game process or installed resource is changed.
Run: python -B -m unittest discover -s tests/tools -p test_compact_dofus20_lossless.py
"""
import contextlib
import ctypes
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path
import subprocess
import tempfile
import types
import unittest
from unittest import mock

SCRIPT = Path(__file__).resolve().parents[2] / "scripts" / "compact-dofus20-lossless.py"
spec = importlib.util.spec_from_file_location("compact_dofus20_lossless_under_test", SCRIPT)
subject = importlib.util.module_from_spec(spec)
spec.loader.exec_module(subject)


class CompactLosslessTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="rufus-compaction-test-")
        self.addCleanup(self.temp.cleanup)
        self.library = Path(self.temp.name) / "Library"
        self.root = self.library / "Dofus20"
        self.root.mkdir(parents=True)
        self.scene = self.put("100.scene20.json", b" " * 4096)
        self.picture = self.put("HD/a.png", b"PNG\x00RGBA" * 800)
        self.animation = self.put("Animations/a.swf", b"CWS\x08animation" * 400)
        self.small = self.put("small.json", b"{}")
        self.compressed = set()

    def put(self, relative, raw):
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(raw)
        return path

    def bytes_by_path(self):
        return {p.relative_to(self.root).as_posix(): p.read_bytes()
                for p in self.root.rglob("*") if p.is_file()}

    def stored(self, path):
        return path.stat().st_size // (2 if path in self.compressed else 1)

    def fake_compact(self, arguments, **kwargs):
        self.assertEqual(["compact.exe", "/c", "/exe:lzx", "/q"], arguments[:4])
        self.assertNotIn("shell", kwargs)
        self.assertEqual(True, kwargs["capture_output"])
        for value in arguments[4:]:
            path = Path(value)
            self.assertTrue(path.is_relative_to(self.root))
            self.assertEqual(".json", path.suffix.lower())
            self.assertGreaterEqual(path.stat().st_size, 4096)
            self.compressed.add(path)
        return types.SimpleNamespace(returncode=0)

    @contextlib.contextmanager
    def windows(self, run=None, stored=None):
        # Replace this module's os reference rather than global os.name; Path
        # must continue using its actual host platform, including on POSIX CI.
        with contextlib.ExitStack() as stack:
            stack.enter_context(mock.patch.object(subject, "os", types.SimpleNamespace(name="nt", walk=os.walk)))
            stack.enter_context(mock.patch.object(subject, "windows_stored_size", side_effect=stored or self.stored))
            stack.enter_context(mock.patch.object(subject.subprocess, "CREATE_NO_WINDOW", 0x08000000, create=True))
            command = stack.enter_context(mock.patch.object(subject.subprocess, "run", side_effect=run or self.fake_compact))
            stack.enter_context(contextlib.redirect_stderr(io.StringIO()))
            yield command

    def test_audit_is_default_and_never_invokes_compact(self):
        original = self.bytes_by_path()
        with self.windows() as command:
            report = subject.compact(self.library)
        command.assert_not_called()
        self.assertFalse(report["applied"])
        self.assertTrue(report["allResourceBytesIdentical"])
        self.assertEqual(4, report["files"])
        self.assertEqual(1, report["jsonSelected"])
        self.assertEqual(0, report["bytesSaved"])
        self.assertEqual(original, self.bytes_by_path())

    def test_apply_preserves_all_bytes_and_hashes_all_resources(self):
        original = self.bytes_by_path()
        expected = {p: [len(raw), hashlib.sha256(raw).hexdigest()] for p, raw in original.items()}
        with self.windows() as command:
            report = subject.compact(self.library, apply=True)
        command.assert_called_once()
        self.assertEqual(expected, subject.fingerprint(subject.resource_files(self.library)[1], self.root))
        self.assertEqual(subject.tree_digest(expected), report["contentTreeSHA256"])
        self.assertEqual(original, self.bytes_by_path())
        self.assertEqual(2048, report["bytesSaved"])
        self.assertEqual(sum(map(len, original.values())), report["logicalBytes"])
        self.assertEqual([], report["failedBatches"])

    def test_selection_is_json_only_with_inclusive_4096_boundary(self):
        upper = self.put("nested/UPPER.JSON", b"a" * 4096)
        self.put("too-small.json", b"b" * 4095)
        self.put("looks-like-json.json.png", b"c" * 6000)
        with self.windows():
            report = subject.compact(self.library, apply=True)
        self.assertEqual({self.scene, upper}, self.compressed)
        self.assertEqual(2, report["jsonSelected"])

    def test_repeat_is_safe_and_reports_zero_additional_savings(self):
        with self.windows():
            first = subject.compact(self.library, apply=True)
            second = subject.compact(self.library, apply=True)
        self.assertEqual(first["contentTreeSHA256"], second["contentTreeSHA256"])
        self.assertEqual(0, second["bytesSaved"])
        self.assertEqual(first["windowsStoredBytesAfter"], second["windowsStoredBytesBefore"])

    def test_batches_have_at_most_32_files_without_shell_string(self):
        for i in range(32):
            self.put(f"batch/{i}.json", b"a" * 4096)
        with self.windows() as command:
            report = subject.compact(self.library, apply=True)
        self.assertEqual(33, report["jsonSelected"])
        self.assertEqual([32, 1], [len(c.args[0]) - 4 for c in command.call_args_list])

    def test_no_eligible_json_causes_no_command(self):
        self.scene.unlink()
        with self.windows() as command:
            report = subject.compact(self.library, apply=True)
        command.assert_not_called()
        self.assertEqual(0, report["jsonSelected"])
        self.assertEqual(0, report["bytesSaved"])

    def test_compact_failure_is_reported_without_claiming_successful_batch(self):
        with self.windows(run=lambda *a, **k: types.SimpleNamespace(returncode=7)):
            report = subject.compact(self.library, apply=True)
        self.assertEqual([{"files": ["100.scene20.json"], "exitCode": 7}], report["failedBatches"])
        self.assertEqual(0, report["bytesSaved"])
        self.assertTrue(report["allResourceBytesIdentical"])

    def test_non_windows_rejected_before_any_resource_io(self):
        with mock.patch.object(subject, "os", types.SimpleNamespace(name="posix")), mock.patch.object(subject, "resource_files") as scan:
            with self.assertRaises(OSError):
                subject.compact(self.library, apply=True)
        scan.assert_not_called()

    def test_concurrent_same_length_content_edit_before_batch_is_rejected(self):
        changed = False
        def stored(path):
            nonlocal changed
            if not changed:
                self.scene.write_bytes(b"x" * 4096)
                changed = True
            return path.stat().st_size
        with self.windows(stored=stored) as command:
            with self.assertRaises(RuntimeError):
                subject.compact(self.library, apply=True)
        command.assert_not_called()

    def test_new_file_symlink_after_initial_fingerprint_is_rejected_before_compact(self):
        active = False
        original = Path.is_symlink
        def stored(path):
            nonlocal active
            active = True
            return path.stat().st_size
        with self.windows(stored=stored) as command, mock.patch.object(Path, "is_symlink", lambda path: (active and path == self.scene) or original(path)):
            with self.assertRaises(ValueError):
                subject.compact(self.library, apply=True)
        command.assert_not_called()

    def test_new_ancestor_junction_after_fingerprint_is_rejected_before_compact(self):
        # Bytes remain identical: only the path is replaced, so a checksum-only
        # guard would not catch this redirection.
        self.scene.unlink()
        nested = self.put("nested/scene.json", b" " * 4096)
        active = False
        def stored(path):
            nonlocal active
            active = True
            return path.stat().st_size
        with self.windows(stored=stored) as command, mock.patch.object(Path, "is_junction", lambda path: active and path == nested.parent, create=True):
            with self.assertRaises(ValueError):
                subject.compact(self.library, apply=True)
        command.assert_not_called()

    def test_new_root_junction_after_fingerprint_is_rejected_before_compact(self):
        active = False
        def stored(path):
            nonlocal active
            active = True
            return path.stat().st_size
        with self.windows(stored=stored) as command, mock.patch.object(Path, "is_junction", lambda path: active and path == self.root, create=True):
            with self.assertRaises(ValueError):
                subject.compact(self.library, apply=True)
        command.assert_not_called()

    def test_validate_rejects_lexical_path_outside_root(self):
        with self.assertRaises(ValueError):
            subject.validate_resource_path(self.library / "outside.json", self.root)

    def test_non_selected_image_mutation_is_detected_by_final_whole_tree(self):
        def mutate(*args, **kwargs):
            self.picture.write_bytes(b"changed RGBA")
            return types.SimpleNamespace(returncode=0)
        with self.windows(run=mutate):
            with self.assertRaises(RuntimeError):
                subject.compact(self.library, apply=True)

    def test_new_resource_during_operation_is_rejected(self):
        def add(*args, **kwargs):
            self.put("new.png", b"new resource")
            return types.SimpleNamespace(returncode=0)
        with self.windows(run=add):
            with self.assertRaises(RuntimeError):
                subject.compact(self.library, apply=True)

    def test_removed_resource_during_operation_is_rejected(self):
        def remove(*args, **kwargs):
            self.animation.unlink()
            return types.SimpleNamespace(returncode=0)
        with self.windows(run=remove):
            with self.assertRaises(RuntimeError):
                subject.compact(self.library, apply=True)

    def test_mutation_during_fingerprinting_is_rejected(self):
        original = subject.digest
        def mutate(path):
            result = original(path)
            path.write_bytes(path.read_bytes() + b"x")
            return result
        with mock.patch.object(subject, "digest", side_effect=mutate):
            with self.assertRaises(RuntimeError):
                subject.fingerprint([self.scene], self.root)

    def test_tree_hash_is_order_independent_and_sensitive_to_native_asset(self):
        initial = subject.fingerprint(subject.resource_files(self.library)[1], self.root)
        self.assertEqual(subject.tree_digest(initial), subject.tree_digest(dict(reversed(list(initial.items())))))
        changed = dict(initial)
        changed["Animations/a.swf"] = [10, "another SHA"]
        self.assertNotEqual(subject.tree_digest(initial), subject.tree_digest(changed))

    def test_root_symlink_is_rejected_before_resolution(self):
        with mock.patch.object(Path, "is_symlink", return_value=True), mock.patch.object(Path, "resolve") as resolve:
            with self.assertRaises(ValueError):
                subject.resource_files(self.library)
        resolve.assert_not_called()

    def test_root_junction_is_rejected_before_resolution(self):
        with mock.patch.object(Path, "is_symlink", return_value=False), mock.patch.object(Path, "is_junction", return_value=True, create=True), mock.patch.object(Path, "resolve") as resolve:
            with self.assertRaises(ValueError):
                subject.resource_files(self.library)
        resolve.assert_not_called()

    def test_nested_directory_symlink_is_rejected(self):
        bad = self.root / "HD"
        original = Path.is_symlink
        with mock.patch.object(Path, "is_symlink", lambda path: path == bad or original(path)):
            with self.assertRaises(ValueError):
                subject.resource_files(self.library)

    def test_nested_directory_junction_is_rejected(self):
        bad = self.root / "HD"
        with mock.patch.object(Path, "is_junction", lambda path: path == bad, create=True):
            with self.assertRaises(ValueError):
                subject.resource_files(self.library)

    def test_file_symlink_is_rejected(self):
        original = Path.is_symlink
        with mock.patch.object(Path, "is_symlink", lambda path: path == self.picture or original(path)):
            with self.assertRaises(ValueError):
                subject.resource_files(self.library)

    def test_resolved_path_traversal_is_rejected_even_without_symlink_flag(self):
        outside = Path(self.temp.name) / "external.png"
        outside.write_bytes(b"external")
        resolve = Path.resolve
        def redirected(path, *args, **kwargs):
            return outside if path == self.picture else resolve(path, *args, **kwargs)
        with mock.patch.object(Path, "resolve", redirected):
            with self.assertRaises(ValueError):
                subject.resource_files(self.library)


class WindowsStoredSizeTests(unittest.TestCase):
    def call(self, low, high, error=0):
        def api(path, high_pointer):
            self.assertEqual("x.json", path)
            high_pointer._obj.value = high
            return low
        function = mock.Mock(side_effect=api)
        kernel = types.SimpleNamespace(GetCompressedFileSizeW=function)
        with mock.patch.object(ctypes, "WinDLL", return_value=kernel, create=True), mock.patch.object(ctypes, "set_last_error", create=True) as clear, mock.patch.object(ctypes, "get_last_error", return_value=error, create=True):
            result = subject.windows_stored_size(Path("x.json"))
        clear.assert_called_once_with(0)
        self.assertEqual(ctypes.c_ulong, function.restype)
        return result

    def test_64_bit_stored_size_combines_high_and_low_words(self):
        self.assertEqual((3 << 32) | 123, self.call(123, 3))

    def test_all_ones_low_word_is_valid_when_last_error_zero(self):
        self.assertEqual(0xffffffff, self.call(0xffffffff, 0))

    def test_windows_error_is_not_reported_as_enormous_stored_size(self):
        with mock.patch.object(ctypes, "WinError", side_effect=OSError("access denied"), create=True):
            with self.assertRaises(OSError):
                self.call(0xffffffff, 0, error=5)


if __name__ == "__main__":
    unittest.main()
