#ifndef STEAMUX_ENGINE_BRIDGE_H
#define STEAMUX_ENGINE_BRIDGE_H

#include <stdint.h>
#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

/// Configures isolated per-game POSIX environment variables (HOME, TMPDIR, SteamAppId,
/// Mono 0%-JIT interpreter flags, and unconditional STEAMUX_BUILTIN_DIRECT_TOUCH=ALWAYS_ON) before dlopen.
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

/// Verifies a real Godot .pck archive header (GDPC magic 0x43504447, format v1..v3, unencrypted).
/// Populates engine major/minor/patch and format version on success and returns 0; negative on error.
int steamux_verify_godot_pck_header(
    const char *pck_path,
    uint32_t *out_major,
    uint32_t *out_minor,
    uint32_t *out_patch,
    uint32_t *out_fmt_ver
);

/// Verifies that a .NET / Mono game assembly (.dll) exists, is non-empty, and starts with MZ (0x4D 0x5A).
/// Returns 0 on valid PE header, negative on missing/corrupt file.
int steamux_verify_pe_assembly_header(const char *dll_path);

/// Verifies that an on-demand iOS runtime dylib exists and carries a valid 64-bit ARM64 Mach-O header
/// (MH_MAGIC_64 0xfeedfacf, CPU_TYPE_ARM64 0x0100000c) before attempting dlopen.
int steamux_verify_macho_arm64_dylib(const char *dylib_path);

/// Dynamically opens a verified on-demand engine runtime pack dylib from Documents/runtimes/<pack>/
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
