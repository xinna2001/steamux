package com.xinna.steamux;

import android.content.Context;
import android.content.SharedPreferences;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;

import java.nio.charset.StandardCharsets;
import java.security.KeyStore;
import java.util.Base64;

import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

/**
 * Hardware-backed Android Keystore AES-256-GCM persistent credential vault.
 * Keeps Steam ~200-day RefreshToken and Nexus Mods API Key encrypted at rest,
 * surviving offline boots and pinned-certificate in-place APK upgrades.
 */
public final class SteaMuxKeystoreVault {
    private static final String KEYSTORE_PROVIDER = "AndroidKeyStore";
    private static final String KEY_ALIAS = "com.xinna.steamux.master.aes256.v1";
    private static final String PREFS_NAME = "steamux_encrypted_vault_v1";
    private static final int GCM_TAG_BITS = 128;

    public enum ReadStatus {
        FOUND,
        NOT_FOUND,
        LOCKED_OR_ERROR
    }

    public static final class ReadResult {
        public final ReadStatus status;
        public final String value;

        public ReadResult(ReadStatus status, String value) {
            this.status = status;
            this.value = value;
        }
    }

    private final SharedPreferences prefs;

    public SteaMuxKeystoreVault(Context context) {
        this.prefs = context.getApplicationContext().getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE);
    }

    public boolean putSecret(String key, String plaintext) {
        if (plaintext == null || plaintext.isEmpty()) {
            return removeSecret(key);
        }
        try {
            SecretKey secretKey = getOrCreateSecretKey();
            Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
            cipher.init(Cipher.ENCRYPT_MODE, secretKey);
            byte[] iv = cipher.getIV();
            byte[] ciphertext = cipher.doFinal(plaintext.getBytes(StandardCharsets.UTF_8));
            String encoded = Base64.getEncoder().encodeToString(iv) + ":" + Base64.getEncoder().encodeToString(ciphertext);
            if (!prefs.edit().putString(key, encoded).commit()) {
                return false;
            }
            ReadResult verify = readSecretWithStatus(key);
            return verify.status == ReadStatus.FOUND && plaintext.equals(verify.value);
        } catch (Exception ignored) {
            // Never fall back to storing unencrypted tokens or silently claiming persistent save
            return false;
        }
    }

    public ReadResult readSecretWithStatus(String key) {
        String raw = prefs.getString(key, null);
        if (raw == null || raw.isEmpty()) {
            return new ReadResult(ReadStatus.NOT_FOUND, null);
        }
        if (!raw.contains(":")) {
            return new ReadResult(ReadStatus.LOCKED_OR_ERROR, null);
        }
        try {
            String[] parts = raw.split(":", 2);
            byte[] iv = Base64.getDecoder().decode(parts[0]);
            byte[] ciphertext = Base64.getDecoder().decode(parts[1]);
            SecretKey secretKey = getOrCreateSecretKey();
            Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
            cipher.init(Cipher.DECRYPT_MODE, secretKey, new GCMParameterSpec(GCM_TAG_BITS, iv));
            byte[] plain = cipher.doFinal(ciphertext);
            return new ReadResult(ReadStatus.FOUND, new String(plain, StandardCharsets.UTF_8));
        } catch (Exception e) {
            // Preserve ciphertext on temporary Keystore lock/error; never delete stored secret on transient lock!
            return new ReadResult(ReadStatus.LOCKED_OR_ERROR, null);
        }
    }

    public String getSecret(String key) {
        ReadResult res = readSecretWithStatus(key);
        return res.status == ReadStatus.FOUND ? res.value : null;
    }

    public boolean removeSecret(String key) {
        return prefs.edit().remove(key).commit();
    }

    private SecretKey getOrCreateSecretKey() throws Exception {
        KeyStore ks = KeyStore.getInstance(KEYSTORE_PROVIDER);
        ks.load(null);
        KeyStore.Entry existing = ks.getEntry(KEY_ALIAS, null);
        if (existing instanceof KeyStore.SecretKeyEntry) {
            return ((KeyStore.SecretKeyEntry) existing).getSecretKey();
        }
        KeyGenerator kg = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, KEYSTORE_PROVIDER);
        KeyGenParameterSpec spec = new KeyGenParameterSpec.Builder(
                KEY_ALIAS,
                KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT
        )
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build();
        kg.init(spec);
        return kg.generateKey();
    }
}
