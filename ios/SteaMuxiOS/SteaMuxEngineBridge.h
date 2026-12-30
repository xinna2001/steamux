#ifndef STEAMUX_ENGINE_BRIDGE_H
#define STEAMUX_ENGINE_BRIDGE_H

#include <stdint.h>
#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

/// Configures isolated per-game POSIX environment variables (HOME, TMPDIR, SteamAppId,
/// Mono 0%-JIT interpreter flags, or HybridCLR register interpreter mode) before dlopen.
int steamux_prepare_isolated_env(
    uint32_t app_id,
    const char *isolated_home,
    const char *isolated_tmp,
    const char *steam_id64,
    const char *boot_mode
);

/// Retargets a Unity 2019.4+ SerializedFile header (v17..v22) in-memory from desktop
/// StandaloneOSX (2, MetalVS/MetalFS) to iOS (9) without mutating the read-only depot file.
/// Returns the previous targetPlatform (>0) on success, or negative error code on failure.
int steamux_retarget_unity_serialized_header(
    uint8_t *buf,
    size_t buf_len,
    int32_t new_target_platform
);

/// Dynamically opens an on-demand engine runtime pack dylib from Documents/runtimes/<pack>/
/// and invokes its entry symbol cleanly on stock non-jailbroken iOS (0% JIT required).
int steamux_boot_engine_dylib(
    const char *dylib_path,
    const char *entry_symbol,
    const char *main_payload_path,
    char *err_buf,
    size_t err_buf_len
);

#ifdef __cplusplus
}
#endif

#endif /* STEAMUX_ENGINE_BRIDGE_H */
