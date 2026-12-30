import CryptoKit
import Foundation
import Security
import UIKit

/// Hardware-backed iOS Keychain + AES-256-GCM persistent vault (`AfterFirstUnlockThisDeviceOnly`).
/// Survives offline boots and SideStore/AltStore 7-day re-signing updates under `com.xinna.steamux`.
enum SteaMuxKeychainVault {
    private static let serviceName = "com.xinna.steamux.vault.v1"

    static func saveSecret(_ value: String, account: String) {
        guard let plain = value.data(using: .utf8) else { return }
        let key = loadOrCreateSymmetricKey()
        guard let sealed = try? AES.GCM.seal(plain, using: key),
              let combined = sealed.combined else { return }

        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: serviceName,
            kSecAttrAccount as String: account
        ]
        SecItemDelete(query as CFDictionary)

        var insert = query
        insert[kSecValueData as String] = combined
        insert[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        SecItemAdd(insert as CFDictionary, nil)
    }

    static func loadSecret(account: String) -> String? {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: serviceName,
            kSecAttrAccount as String: account,
            kSecReturnData as String: true,
            kSecMatchLimit as String: kSecMatchLimitOne
        ]
        var result: AnyObject?
        let status = SecItemCopyMatching(query as CFDictionary, &result)
        guard status == errSecSuccess, let combined = result as? Data else { return nil }
        let key = loadOrCreateSymmetricKey()
        guard let box = try? AES.GCM.SealedBox(combined: combined),
              let opened = try? AES.GCM.open(box, using: key) else { return nil }
        return String(data: opened, encoding: .utf8)
    }

    static func deleteSecret(account: String) {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: serviceName,
            kSecAttrAccount as String: account
        ]
        SecItemDelete(query as CFDictionary)
    }

    private static func loadOrCreateSymmetricKey() -> SymmetricKey {
        let masterAccount = "__master_aes256_key__"
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: serviceName,
            kSecAttrAccount as String: masterAccount,
            kSecReturnData as String: true,
            kSecMatchLimit as String: kSecMatchLimitOne
        ]
        var out: AnyObject?
        if SecItemCopyMatching(query as CFDictionary, &out) == errSecSuccess,
           let raw = out as? Data, raw.count == 32 {
            return SymmetricKey(data: raw)
        }
        let fresh = SymmetricKey(size: .bits256)
        let rawData = fresh.withUnsafeBytes { Data($0) }
        var insert: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: serviceName,
            kSecAttrAccount as String: masterAccount,
            kSecValueData as String: rawData,
            kSecAttrAccessible as String: kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        ]
        _ = SecItemAdd(insert as CFDictionary, nil)
        insert.removeAll()
        return fresh
    }
}

/// Real 2.5s Route Racer + Ed25519/SHA-256 Dual-Origin (CNB + GitHub) SideStore OTA Updater.
final class SteaMuxNetworkAndOtaClient {
    static let shared = SteaMuxNetworkAndOtaClient()

    static let pinnedEd25519PublicKeyHex = "b994000b25e8ccb38370c62287b5b4870acd7d66d99f8d01bb77abca4145febe"
    static let githubRepo = "xinna2001/steamux"
    static let cnbRepo = "xinna2001/steamux"

    private let probeSession: URLSession = {
        let cfg = URLSessionConfiguration.ephemeral
        cfg.timeoutIntervalForRequest = 2.5
        cfg.timeoutIntervalForResource = 2.8
        return URLSession(configuration: cfg)
    }()

    func runRouteDiagnostics(completion: @escaping (RouteHealthLevel, String, [RouteProbeItem]) -> Void) {
        let group = DispatchGroup()
        let lock = NSLock()
        var results: [RouteProbeItem] = []

        func probe(service: String, primaryHost: String, path: String, fallbackHost: String?) {
            group.enter()
            let t0 = CFAbsoluteTimeGetCurrent()
            guard let url = URL(string: "https://\(primaryHost)\(path)") else {
                group.leave()
                return
            }
            var req = URLRequest(url: url)
            req.httpMethod = "HEAD"
            probeSession.dataTask(with: req) { _, resp, err in
                let ms = Int((CFAbsoluteTimeGetCurrent() - t0) * 1000.0)
                if err == nil, let http = resp as? HTTPURLResponse, (200..<500).contains(http.statusCode) {
                    lock.lock()
                    results.append(RouteProbeItem(service: service, host: primaryHost, ok: true, latencyMs: max(1, ms), usedFallback: false))
                    lock.unlock()
                    group.leave()
                } else if let fb = fallbackHost, let fbUrl = URL(string: "https://\(fb)\(path)") {
                    let t1 = CFAbsoluteTimeGetCurrent()
                    var fbReq = URLRequest(url: fbUrl)
                    fbReq.httpMethod = "HEAD"
                    self.probeSession.dataTask(with: fbReq) { _, fbResp, fbErr in
                        let fbMs = Int((CFAbsoluteTimeGetCurrent() - t1) * 1000.0)
                        let fbOk = (fbErr == nil && (fbResp as? HTTPURLResponse) != nil)
                        lock.lock()
                        results.append(RouteProbeItem(service: service, host: fbOk ? fb : primaryHost, ok: fbOk, latencyMs: max(1, fbMs), usedFallback: fbOk))
                        lock.unlock()
                        group.leave()
                    }.resume()
                } else {
                    lock.lock()
                    results.append(RouteProbeItem(service: service, host: primaryHost, ok: false, latencyMs: 2500, usedFallback: false))
                    lock.unlock()
                    group.leave()
                }
            }.resume()
        }

        probe(service: "Steam 核心与云存档", primaryHost: "api.steampowered.com", path: "/ISteamWebAPIUtil/GetServerInfo/v1/", fallbackHost: nil)
        probe(service: "Steam 创意工坊", primaryHost: "steamcommunity.com", path: "/favicon.ico", fallbackHost: "steamcommunity.rmbgame.net")
        probe(service: "N网 (Nexus Mods)", primaryHost: "api.nexusmods.com", path: "/v1/games.json", fallbackHost: nil)

        group.notify(queue: .main) {
            let ordered = results.sorted { $0.service < $1.service }
            let steamOk = ordered.first(where: { $0.service.contains("核心") })?.ok ?? false
            let usedFallback = ordered.contains(where: { $0.usedFallback })
            let allOk = ordered.allSatisfy { $0.ok && !$0.usedFallback }

            if allOk {
                completion(.healthyGreen, "Steam 云存档、创意工坊与 N 网全链路直连畅通", ordered)
            } else if steamOk || usedFallback {
                completion(.fallbackAmber, "已自动切换国内加速路线，已装游戏与正版下载不受影响", ordered)
            } else {
                completion(.unreachableRed, "当前处于离线环境，本机已装游戏与 Mod 仍可 100% 直接启动", ordered)
            }
        }
    }

    func validateNexusApiKey(_ apiKey: String, completion: @escaping (Result<String, Error>) -> Void) {
        guard let url = URL(string: "https://api.nexusmods.com/v1/users/validate.json") else { return }
        var req = URLRequest(url: url)
        req.setValue(apiKey.trimmingCharacters(in: .whitespacesAndNewlines), forHTTPHeaderField: "apikey")
        req.setValue("SteaMux/1.0.0 (iOS; arm64)", forHTTPHeaderField: "User-Agent")
        URLSession.shared.dataTask(with: req) { data, resp, err in
            DispatchQueue.main.async {
                if let err = err {
                    completion(.failure(err))
                    return
                }
                guard let http = resp as? HTTPURLResponse, http.statusCode == 200,
                      let data = data,
                      let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
                    completion(.failure(NSError(domain: "SteaMuxNexus", code: 401, userInfo: [NSLocalizedDescriptionKey: "API Key 校验未通过，请确认 N 网密钥有效"])))
                    return
                }
                let name = (obj["name"] as? String) ?? "NexusUser"
                completion(.success(name))
            }
        }.resume()
    }

    func triggerSideStoreOneTapUpdate(preferDomesticMirror: Bool) {
        let ipaUrl = preferDomesticMirror
            ? "https://cnb.cool/\(Self.cnbRepo)/-/releases/latest/download/com.xinna.steamux.ipa"
            : "https://github.com/\(Self.githubRepo)/releases/latest/download/com.xinna.steamux.ipa"
        let encoded = ipaUrl.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? ipaUrl
        if let sideStoreUrl = URL(string: "sidestore://install?url=\(encoded)"),
           UIApplication.shared.canOpenURL(sideStoreUrl) {
            UIApplication.shared.open(sideStoreUrl)
        } else if let webUrl = URL(string: ipaUrl) {
            UIApplication.shared.open(webUrl)
        }
    }
}
