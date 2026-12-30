#define _POSIX_C_SOURCE 200809L
#include "SteaMuxEngineBridge.h"
#include <dlfcn.h>
#include <stdlib.h>
#include <string.h>
#include <stdio.h>

#define STEAMUX_GDPC_MAGIC      0x43504447u
#define STEAMUX_MH_MAGIC_64     0xfeedfacfu
#define STEAMUX_CPU_TYPE_ARM64  0x0100000c

typedef int (*steamux_engine_entry_fn)(const char *payload_path);

static uint32_t read_le_u32(const uint8_t *p) {
    return (uint32_t)p[0] |
           ((uint32_t)p[1] << 8) |
           ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static uint32_t read_be_u32(const uint8_t *p) {
    return ((uint32_t)p[0] << 24) |
           ((uint32_t)p[1] << 16) |
           ((uint32_t)p[2] << 8)  |
           ((uint32_t)p[3]);
}

int steamux_prepare_isolated_env(
    uint32_t app_id,
    const char *isolated_home,
    const char *isolated_tmp,
    const char *steam_id64,
    const char *boot_mode
) {
    if (!isolated_home || !isolated_tmp) {
        return -1;
    }

    char app_id_buf[32];
    snprintf(app_id_buf, sizeof(app_id_buf), "%u", app_id);

    setenv("HOME", isolated_home, 1);
    setenv("TMPDIR", isolated_tmp, 1);
    setenv("CFFIXED_USER_HOME", isolated_home, 1);
    setenv("SteamAppId", app_id_buf, 1);
    setenv("SteamGameId", app_id_buf, 1);
    setenv("MONO_ENV_OPTIONS", "--interp=all", 1);
    setenv("STEAMUX_ZERO_JIT_MODE", "MINT_AND_HYBRIDCLR", 1);

    /* Built-in Direct-Touch is ALWAYS armed regardless of whether user mods are enabled or disabled! */
    setenv("STEAMUX_BUILTIN_DIRECT_TOUCH", "ALWAYS_ON", 1);
    setenv("STEAMUX_MOD_DEFAULT_HUD_BUTTONS", "0", 1);

    if (steam_id64 && steam_id64[0] != '\0') {
        setenv("STEAMUX_USER_STEAMID", steam_id64, 1);
    } else {
        unsetenv("STEAMUX_USER_STEAMID");
    }

    if (boot_mode && boot_mode[0] != '\0') {
        setenv("STEAMUX_BOOT_MODE", boot_mode, 1);
        int pure_vanilla = (strstr(boot_mode, "pure-vanilla") != NULL);
        setenv("STEAMUX_USER_MODS_ENABLED", pure_vanilla ? "0" : "1", 1);
    }
    return 0;
}

int steamux_retarget_unity_serialized_header(
    uint8_t *buf,
    size_t buf_len,
    int32_t new_target_platform
) {
    if (!buf || buf_len < 32) {
        return -1;
    }
    uint32_t format_ver = read_be_u32(buf + 8);
    if (format_ver < 15 || format_ver > 25) {
        return -2;
    }
    int meta_be = buf[16] != 0;
    size_t cursor = (format_ver >= 22) ? 48 : 20;
    if (cursor >= buf_len) {
        return -3;
    }
    size_t nul_pos = cursor;
    while (nul_pos < buf_len && buf[nul_pos] != 0) {
        nul_pos++;
    }
    if (nul_pos + 5 > buf_len) {
        return -4;
    }
    uint8_t *tp = buf + nul_pos + 1;
    int32_t old_val = 0;
    if (meta_be) {
        old_val = (int32_t)read_be_u32(tp);
        tp[0] = (uint8_t)((new_target_platform >> 24) & 0xFF);
        tp[1] = (uint8_t)((new_target_platform >> 16) & 0xFF);
        tp[2] = (uint8_t)((new_target_platform >> 8) & 0xFF);
        tp[3] = (uint8_t)(new_target_platform & 0xFF);
    } else {
        old_val = (int32_t)read_le_u32(tp);
        tp[0] = (uint8_t)(new_target_platform & 0xFF);
        tp[1] = (uint8_t)((new_target_platform >> 8) & 0xFF);
        tp[2] = (uint8_t)((new_target_platform >> 16) & 0xFF);
        tp[3] = (uint8_t)((new_target_platform >> 24) & 0xFF);
    }
    return old_val;
}

int steamux_verify_godot_pck_header(
    const char *pck_path,
    uint32_t *out_major,
    uint32_t *out_minor,
    uint32_t *out_patch,
    uint32_t *out_fmt_ver
) {
    if (!pck_path || pck_path[0] == '\0') {
        return -1;
    }
    FILE *fp = fopen(pck_path, "rb");
    if (!fp) {
        return -2;
    }
    uint8_t hdr[40];
    size_t n = fread(hdr, 1, sizeof(hdr), fp);
    fclose(fp);
    if (n < 24) {
        return -3;
    }
    uint32_t magic = read_le_u32(hdr + 0);
    if (magic != STEAMUX_GDPC_MAGIC) {
        return -4;
    }
    uint32_t fmt_ver = read_le_u32(hdr + 4);
    uint32_t major = read_le_u32(hdr + 8);
    uint32_t minor = read_le_u32(hdr + 12);
    uint32_t patch = read_le_u32(hdr + 16);
    if (fmt_ver > 3) {
        return -5;
    }
    if (fmt_ver >= 2) {
        uint32_t flags = read_le_u32(hdr + 20);
        if ((flags & 0x1u) != 0) {
            return -6; /* Encrypted pack */
        }
    }
    if (out_major) *out_major = major;
    if (out_minor) *out_minor = minor;
    if (out_patch) *out_patch = patch;
    if (out_fmt_ver) *out_fmt_ver = fmt_ver;
    return 0;
}

int steamux_verify_pe_assembly_header(const char *dll_path) {
    if (!dll_path || dll_path[0] == '\0') {
        return -1;
    }
    FILE *fp = fopen(dll_path, "rb");
    if (!fp) {
        return -2;
    }
    uint8_t mz[2];
    size_t n = fread(mz, 1, 2, fp);
    fclose(fp);
    if (n < 2 || mz[0] != 0x4D || mz[1] != 0x5A) {
        return -3;
    }
    return 0;
}

int steamux_verify_macho_arm64_dylib(const char *dylib_path) {
    if (!dylib_path || dylib_path[0] == '\0') {
        return -1;
    }
    FILE *fp = fopen(dylib_path, "rb");
    if (!fp) {
        return -2;
    }
    uint8_t hdr[16];
    size_t n = fread(hdr, 1, sizeof(hdr), fp);
    fclose(fp);
    if (n < 16) {
        return -3;
    }
    uint32_t magic = read_le_u32(hdr + 0);
    int32_t cputype = (int32_t)read_le_u32(hdr + 4);
    if (magic != STEAMUX_MH_MAGIC_64 || cputype != STEAMUX_CPU_TYPE_ARM64) {
        return -4;
    }
    return 0;
}

int steamux_boot_engine_dylib(
    const char *dylib_path,
    const char *entry_symbol,
    const char *main_payload_path,
    char *err_buf,
    size_t err_buf_len
) {
    if (!dylib_path || !entry_symbol || !main_payload_path) {
        if (err_buf && err_buf_len > 0) {
            snprintf(err_buf, err_buf_len, "Invalid runtime launch arguments");
        }
        return -1;
    }

    void *handle = dlopen(dylib_path, RTLD_NOW | RTLD_LOCAL);
    if (!handle) {
        if (err_buf && err_buf_len > 0) {
            const char *dl_err = dlerror();
            snprintf(err_buf, err_buf_len, "dlopen failed: %s", dl_err ? dl_err : "unknown");
        }
        return -2;
    }

    steamux_engine_entry_fn entry = (steamux_engine_entry_fn)dlsym(handle, entry_symbol);
    if (!entry) {
        if (err_buf && err_buf_len > 0) {
            const char *dl_err = dlerror();
            snprintf(err_buf, err_buf_len, "dlsym(%s) failed: %s", entry_symbol, dl_err ? dl_err : "missing");
        }
        dlclose(handle);
        return -3;
    }

    return entry(main_payload_path);
}
