"""Exercise the native preload hook's file choice without starting Mono or the game."""
import pathlib
import re
import shutil
import subprocess
import tempfile
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[1]


class GameAssemblyHookTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temporary = tempfile.TemporaryDirectory()
        cls.folder = pathlib.Path(cls.temporary.name)
        header = cls.folder / "mono/metadata/assembly.h"
        header.parent.mkdir(parents=True)
        header.write_text("""
            typedef struct { const char *name; } MonoAssemblyName;
            typedef struct { int unused; } MonoAssembly;
            typedef MonoAssembly *(*Hook)(MonoAssemblyName *, char **, void *);
            static Hook installed;
            static int ready_at_install;
            static const char *nested;
            static void mono_install_assembly_preload_hook(Hook hook, void *data) {
                const char *env = getenv("DOTNET_MODIFIABLE_ASSEMBLIES");
                ready_at_install = env && !strcmp(env, "debug");
                installed = hook;
            }
            static const char *mono_assembly_name_get_name(MonoAssemblyName *name) { return name->name; }
            static MonoAssembly *mono_assembly_open(const char *path, void *status) {
                static MonoAssembly result;
                puts(path);
                if (nested) {
                    MonoAssemblyName dependency = { nested };
                    nested = NULL;
                    if (!installed(&dependency, NULL, NULL)) return NULL;
                }
                return &result;
            }
        """)
        source = cls.folder / "hook.c"
        source.write_text('''
            #include <stdio.h>
            #include <stdlib.h>
            #include <string.h>
            static const char *test_home;
            static char *test_getenv(const char *key) {
                return strcmp(key, "HOME") == 0 ? (char *)test_home : getenv(key);
            }
            #define getenv test_getenv
            #include "game_assembly_hook.c"
            #undef getenv
            int main(int argc, char **argv) {
                test_home = argv[1];
                if (strcmp(argv[2], "unset") == 0)
                    unsetenv("STS2_MODS");
                else
                    setenv("STS2_MODS", argv[2], 1);
                unsetenv("DOTNET_MODIFIABLE_ASSEMBLIES");
                sts2_install_game_assembly_hook();
                fprintf(stderr, "mods=%s modifiable=%s", getenv("STS2_MODS"), ready_at_install ? "debug" : "unset");
                for (int i = 3; i < argc; i++) {
                    if (argv[i][0] == '@') {
                        setenv("STS2_MODS", argv[i] + 1, 1);
                        continue;
                    }
                    if (argv[i][0] == '+') {
                        nested = argv[i] + 1;
                        continue;
                    }
                    MonoAssemblyName name = { strcmp(argv[i], "<null>") == 0 ? NULL : argv[i] };
                    MonoAssemblyName *arg = strcmp(argv[i], "<null-struct>") == 0 ? NULL : &name;
                    if (!installed(arg, NULL, NULL)) return 2;
                }
                return 0;
            }
        ''')
        cls.executable = cls.folder / "hook"
        compiler = shutil.which("clang") or shutil.which("gcc")
        if not compiler:
            raise unittest.SkipTest("clang is needed for the native preload hook check")
        subprocess.run([compiler, "-I", str(cls.folder), "-I", str(ROOT / "tools/mono"),
                        str(source), "-o", str(cls.executable)], check=True, capture_output=True)

    @classmethod
    def tearDownClass(cls):
        cls.temporary.cleanup()

    def setUp(self):
        self.home = self.folder / self._testMethodName
        self.game = self.home / "Documents/game"
        self.game.mkdir(parents=True)
        (self.game / "sts2.dll").write_bytes(b"woven")

    def load(self, mode, name="sts2", *actions):
        return subprocess.run([str(self.executable), str(self.home), mode, name, *actions],
                              capture_output=True, text=True)

    def saved_choice(self, text):
        launcher = self.home / "Documents/launcher"
        launcher.mkdir(parents=True)
        (launcher / "mods-enabled").write_text(text)

    def test_saved_choice_on_maps_woven_assembly_and_allows_updates(self):
        self.saved_choice("1\n")
        result = self.load("unset")
        self.assertEqual(result.stdout.strip(), str(self.game / "sts2.dll"))
        self.assertEqual(result.stderr, "mods=1 modifiable=debug")

    def test_launch_value_wins_over_the_saved_choice(self):
        self.saved_choice("1\n")
        (self.game / "sts2.unmodded.dll").write_bytes(b"plain")
        result = self.load("0")
        self.assertEqual(result.stdout.strip(), str(self.game / "sts2.unmodded.dll"))
        self.assertEqual(result.stderr, "mods=0 modifiable=debug")

    def test_off_and_default_map_plain_assembly(self):
        (self.game / "sts2.unmodded.dll").write_bytes(b"plain")
        for mode in ("unset", "0", "invalid"):
            with self.subTest(mode=mode):
                result = self.load(mode)
                self.assertEqual(result.returncode, 0)
                self.assertEqual(result.stdout.strip(), str(self.game / "sts2.unmodded.dll"))
                self.assertEqual(result.stderr, "mods=0 modifiable=debug")

    def test_on_maps_woven_assembly(self):
        result = self.load("1")
        self.assertEqual(result.returncode, 0)
        self.assertEqual(result.stdout.strip(), str(self.game / "sts2.dll"))
        self.assertEqual(result.stderr, "mods=1 modifiable=debug")

    def test_missing_plain_never_falls_back_to_woven(self):
        result = self.load("0")
        self.assertEqual(result.returncode, 2)
        self.assertEqual(result.stdout, "")

    def test_plain_game_dependencies_still_resolve(self):
        # Exercise all loose dependencies in GameLayout.Files, including future additions.
        source = (ROOT / "src/STS2Mobile.GamePatcher/GameProfile.cs").read_text()
        deps = re.findall(r'new\(DepotAssemblies \+ "[^"]+\.dll", "([^"/]+)\.dll"', source)
        self.assertTrue(deps)
        for name in deps:
            with self.subTest(name=name):
                dll = self.game / (name + ".dll")
                dll.write_bytes(b"dependency")
                result = self.load("0", name)
                self.assertEqual(result.returncode, 0)
                self.assertEqual(result.stdout.strip(), str(dll))

    def test_switch_on_before_first_load_does_not_require_a_relaunch(self):
        self.saved_choice("0\n")
        result = self.load("unset", "@1", "sts2")
        self.assertEqual(result.stderr, "mods=0 modifiable=debug")
        self.assertEqual(result.returncode, 0)
        self.assertEqual(result.stdout.strip(), str(self.game / "sts2.dll"))

    def test_switch_on_then_off_before_play_remains_plain(self):
        (self.game / "sts2.unmodded.dll").write_bytes(b"plain")
        result = self.load("0", "@1", "@0", "sts2")
        self.assertEqual(result.stderr, "mods=0 modifiable=debug")
        self.assertEqual(result.returncode, 0)
        self.assertEqual(result.stdout.strip(), str(self.game / "sts2.unmodded.dll"))

    def test_preference_survives_equivalent_cold_starts_and_one_off_override(self):
        self.saved_choice("1\n")
        (self.game / "sts2.unmodded.dll").write_bytes(b"plain")
        for mode, expected in (("unset", "sts2.dll"), ("0", "sts2.unmodded.dll"), ("unset", "sts2.dll")):
            with self.subTest(mode=mode):
                result = self.load(mode)
                self.assertEqual(result.returncode, 0)
                self.assertEqual(result.stdout.strip(), str(self.game / expected))

    def test_explicit_on_overrides_saved_off_without_rewriting_it(self):
        self.saved_choice("0\n")
        (self.game / "sts2.unmodded.dll").write_bytes(b"plain")
        self.assertEqual(self.load("1").stdout.strip(), str(self.game / "sts2.dll"))
        self.assertEqual(self.load("unset").stdout.strip(), str(self.game / "sts2.unmodded.dll"))

    def test_only_a_modded_game_can_request_a_code_mod(self):
        (self.game / "ExampleMod.dll").write_bytes(b"mod")
        (self.game / "sts2.unmodded.dll").write_bytes(b"plain")
        for mode, actions in (("0", []), ("1", []), ("0", ["sts2"]), ("0", ["sts2", "@1"]), ("1", ["sts2", "@0"])):
            with self.subTest(mode=mode, actions=actions):
                result = self.load(mode, *actions, "ExampleMod")
                self.assertEqual(result.returncode, 2)
                self.assertNotIn("ExampleMod.dll", result.stdout)
        result = self.load("0", "@1", "sts2", "ExampleMod")
        self.assertEqual(result.returncode, 0)
        self.assertEqual(result.stdout.splitlines(), [str(self.game / "sts2.dll"), str(self.game / "ExampleMod.dll")])

    def test_nested_dependencies_resolve_while_opening_the_game(self):
        (self.game / "sts2.unmodded.dll").write_bytes(b"plain")
        (self.game / "ExampleMod.dll").write_bytes(b"mod")
        (self.game / "SmartFormat.dll").write_bytes(b"dependency")
        for mode, dependency, allowed in (
            ("0", "SmartFormat", True),
            ("1", "SmartFormat", True),
            ("1", "ExampleMod", True),
            ("0", "ExampleMod", False),
        ):
            with self.subTest(mode=mode, dependency=dependency):
                result = self.load("0", "@" + mode, "+" + dependency, "sts2")
                self.assertEqual(result.returncode, 0 if allowed else 2)
                self.assertEqual(str(self.game / (dependency + ".dll")) in result.stdout.splitlines(), allowed)

    def test_changing_mode_after_open_never_loads_the_other_game_in_process(self):
        (self.game / "sts2.unmodded.dll").write_bytes(b"plain")
        for mode, change, expected in (("0", "@1", "sts2.unmodded.dll"), ("1", "@0", "sts2.dll")):
            with self.subTest(mode=mode):
                result = self.load(mode, "sts2", change, "sts2")
                self.assertEqual(result.returncode, 2)
                self.assertEqual(result.stdout.splitlines(), [str(self.game / expected)])

    def test_corrupt_choice_and_symlinks_do_not_enable_mods(self):
        self.saved_choice("1" + " " * 20 + "invalid")
        (self.game / "sts2.unmodded.dll").symlink_to(self.game / "sts2.dll")
        result = self.load("unset")
        self.assertEqual(result.stderr, "mods=0 modifiable=debug")
        self.assertEqual(result.returncode, 2)
        self.assertEqual(result.stdout, "")

    def test_recovery_start_can_disable_saved_mods_before_loading(self):
        self.saved_choice("1\n")
        (self.game / "sts2.unmodded.dll").write_bytes(b"plain")
        result = self.load("unset", "@0", "sts2")
        self.assertEqual(result.returncode, 0)
        self.assertEqual(result.stdout.strip(), str(self.game / "sts2.unmodded.dll"))

    def test_null_empty_and_traversal_names_are_refused(self):
        (self.home / "Documents/evil.dll").write_bytes(b"evil")
        sub = self.game / "sub"
        sub.mkdir()
        (sub / "evil.dll").write_bytes(b"evil")
        for bad in ("<null-struct>", "<null>", "", "../evil", "..", "a..b", "sub/evil", r"sub\evil"):
            with self.subTest(name=bad):
                result = self.load("0", bad)
                self.assertEqual(result.returncode, 2)
                self.assertEqual(result.stdout, "")
