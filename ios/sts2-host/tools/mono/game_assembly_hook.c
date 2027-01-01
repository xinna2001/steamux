// Loads game assemblies from the app's data folder, since the app holds no game files. Linked into the Mono library by
// tools/mono/build_mono.py.
//
// Mono asks this after it has searched the embedded assemblies, so a file here can never replace an assembly of the app.
// The hook is in place before managed code runs, because a reference that fails once stays failed for that image.
// Mono maps the file, so its image is page aligned and keeps its exception clauses (workaround 8).
#include <ctype.h>
#include <limits.h>
#include <stdatomic.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <strings.h>
#include <sys/stat.h>
#include <mono/metadata/assembly.h>

// These are the only loose dependencies of the plain game (GameLayout.UnchangedAssemblies).
// A previous modded launch may have left other DLLs in the same folder.
static int
sts2_game_dependency (const char *name)
{
    return !strcasecmp (name, "Steamworks.NET") || !strcasecmp (name, "SmartFormat")
        || !strcasecmp (name, "SmartFormat.ZString");
}

// A preference change is valid until the first load, never a request to replace a live image.
enum { STS2_UNLOADED, STS2_OPENING_PLAIN, STS2_OPENING_MODDED, STS2_PLAIN, STS2_MODDED };
static atomic_int sts2_loaded_mode = STS2_UNLOADED;

static MonoAssembly *
sts2_load_game_assembly (MonoAssemblyName *name, char **assemblies_path, void *user_data)
{
    const char *home = getenv ("HOME");
    const char *assembly = name ? mono_assembly_name_get_name (name) : NULL;
    if (!assembly || !assembly[0] || strchr (assembly, '/') || strchr (assembly, '\\') || strstr (assembly, ".."))
        return NULL;
    const char *mods = getenv ("STS2_MODS");
    int mode = mods && !strcmp (mods, "1") ? STS2_MODDED : STS2_PLAIN;
    int is_game = !strcasecmp (assembly, "sts2");
    if (is_game)
        assembly = mode == STS2_MODDED ? "sts2" : "sts2.unmodded";
    else if (!strcasecmp (assembly, "sts2.unmodded"))
        return NULL;
    else if (!sts2_game_dependency (assembly)) {
        // The woven assembly may request a dependency inside mono_assembly_open.
        int selected = atomic_load (&sts2_loaded_mode);
        if (mode != STS2_MODDED || (selected != STS2_OPENING_MODDED && selected != STS2_MODDED))
            return NULL;
    }
    char path[PATH_MAX];
    struct stat file;
    int written = home ? snprintf (path, sizeof path, "%s/Documents/game/%s.dll", home, assembly) : -1;
    if (written < 0 || written >= (int)sizeof path)
        return NULL;
    if (lstat (path, &file) != 0 || !S_ISREG (file.st_mode))
        return NULL;
    if (!is_game)
        return mono_assembly_open (path, NULL);
    int expected = STS2_UNLOADED;
    int opening = mode == STS2_MODDED ? STS2_OPENING_MODDED : STS2_OPENING_PLAIN;
    if (!atomic_compare_exchange_strong (&sts2_loaded_mode, &expected, opening))
        return expected == mode ? mono_assembly_open (path, NULL) : NULL;
    MonoAssembly *result = mono_assembly_open (path, NULL);
    atomic_store (&sts2_loaded_mode, result ? mode : STS2_UNLOADED);
    return result;
}

// The launcher's initial preference. A launch may set
// STS2_MODS to 1 or 0 itself; otherwise the saved choice counts (ModLaunchSettings in STS2Mobile.Platform, which reads
// the value set here).
static int
sts2_mods_on (const char *home)
{
    const char *mods = getenv ("STS2_MODS");
    if (mods && (strcmp (mods, "1") == 0 || strcmp (mods, "0") == 0))
        return mods[0] == '1';
    char path[PATH_MAX], text[16] = { 0 };
    if (!home || snprintf (path, sizeof path, "%s/Documents/launcher/mods-enabled", home) >= (int)sizeof path)
        return 0;
    FILE *file = fopen (path, "r");
    if (!file)
        return 0;
    size_t length = fread (text, 1, sizeof text - 1, file);
    int complete = !ferror (file) && feof (file);
    fclose (file);
    if (!complete)
        return 0;
    size_t start = 0;
    while (start < length && isspace ((unsigned char)text[start]))
        start++;
    while (length > start && isspace ((unsigned char)text[length - 1]))
        length--;
    return length - start == 1 && text[start] == '1';
}

__attribute__((constructor)) static void
sts2_install_game_assembly_hook (void)
{
    int mods = sts2_mods_on (getenv ("HOME"));
    setenv ("STS2_MODS", mods ? "1" : "0", 1);
    // Mono reads this capability once, before the player can edit the launcher switch.
    // This never turns mods on. The hook still reads STS2_MODS at Play and the plain
    // game remains unmarked for updates (see GameAssemblyBuilder and updatable_assembly.c).
    setenv ("DOTNET_MODIFIABLE_ASSEMBLIES", "debug", 1);
    mono_install_assembly_preload_hook (sts2_load_game_assembly, NULL);
}
