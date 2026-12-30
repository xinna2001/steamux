#define _POSIX_C_SOURCE 200809L
#include "SteaMuxEngineBridge.h"
#include <dlfcn.h>
#include <stdlib.h>
#include <string.h>
#include <stdio.h>

typedef int (*steamux_engine_entry_fn)(const char *payload_path);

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

    if (steam_id64 && steam_id64[0] != '\0') {
        setenv("STEAMUX_USER_STEAMID", steam_id64, 1);
    }
    if (boot_mode && boot_mode[0] != '\0') {
        setenv("STEAMUX_BOOT_MODE", boot_mode, 1);
    }
    return 0;
}

static uint32_t read_be_u32(const uint8_t *p) {
    return ((uint32_t)p[0] << 24) |
           ((uint32_t)p[1] << 16) |
           ((uint32_t)p[2] << 8)  |
           ((uint32_t)p[3]);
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
        old_val = (int32_t)((uint32_t)tp[0] |
                            ((uint32_t)tp[1] << 8) |
                            ((uint32_t)tp[2] << 16) |
                            ((uint32_t)tp[3] << 24));
        tp[0] = (uint8_t)(new_target_platform & 0xFF);
        tp[1] = (uint8_t)((new_target_platform >> 8) & 0xFF);
        tp[2] = (uint8_t)((new_target_platform >> 16) & 0xFF);
        tp[3] = (uint8_t)((new_target_platform >> 24) & 0xFF);
    }
    return old_val;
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
