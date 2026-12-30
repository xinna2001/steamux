#import <UIKit/UIKit.h>
#include <os/lock.h>
#include <ifaddrs.h>
#include <net/if.h>
#include <arpa/inet.h>
#include <netinet/in.h>
#include <sys/socket.h>
#include <stdlib.h>
#include <string.h>
#include "ed25519_verify.h"

// Pinned Ed25519 release-manifest public key (shared across SteaMux & ARMux dual-origin pipeline).
static const char *kPinnedEd25519PubHex = "b994000b25e8ccb38370c62287b5b4870acd7d66d99f8d01bb77abca4145febe";

// Shows the exact address and opens it in the system browser only on Open. Each caller builds its own address, so nothing that can
// reach these functions can open any other page.
static int present_open_prompt(NSString *title, NSString *address) {
	if (!NSThread.isMainThread) {
		return 0;
	}
	for (UIScene *scene in UIApplication.sharedApplication.connectedScenes) {
		if (![scene isKindOfClass:UIWindowScene.class] || scene.activationState != UISceneActivationStateForegroundActive) {
			continue;
		}
		for (UIWindow *window in ((UIWindowScene *)scene).windows) {
			UIViewController *presenter = window.rootViewController;
			if (!window.isKeyWindow || !presenter || presenter.presentedViewController) {
				continue;
			}
			UIAlertController *prompt = [UIAlertController alertControllerWithTitle:title message:address preferredStyle:UIAlertControllerStyleAlert];
			[prompt addAction:[UIAlertAction actionWithTitle:@"取消" style:UIAlertActionStyleCancel handler:nil]];
			[prompt addAction:[UIAlertAction actionWithTitle:@"打开" style:UIAlertActionStyleDefault handler:^(UIAlertAction *) {
				[UIApplication.sharedApplication openURL:[NSURL URLWithString:address] options:@{} completionHandler:nil];
			}]];
			[presenter presentViewController:prompt animated:YES completion:nil];
			return 1;
		}
	}
	return 0;
}

extern "C" __attribute__((used, visibility("default"))) int sts2_request_steam_profile(uint64_t steamId) {
	return present_open_prompt(@"打开 Steam 个人主页？",
		[NSString stringWithFormat:@"https://steamcommunity.com/profiles/%llu", (unsigned long long)steamId]);
}

extern "C" __attribute__((used, visibility("default"))) int sts2_request_store_page(void) {
	return present_open_prompt(@"前往 Steam 商店？", @"https://store.steampowered.com/app/2868840/");
}

extern "C" __attribute__((used, visibility("default"))) int sts2_request_releases_page(void) {
	return present_open_prompt(@"打开 SteaMux 发布页？", @"https://github.com/xinna2001/steamux/releases");
}

extern "C" __attribute__((used, visibility("default"))) int sts2_request_app_store_page(uint32_t appId) {
	return present_open_prompt(@"前往 Steam 商店？",
		[NSString stringWithFormat:@"https://store.steampowered.com/app/%u/", (unsigned int)appId]);
}

extern "C" __attribute__((used, visibility("default"))) int sts2_request_nexus_mods_page(uint32_t appId) {
	NSString *url = @"https://www.nexusmods.com/games/slaythespire2/mods";
	if (appId == 413150) {
		url = @"https://www.nexusmods.com/stardewvalley/mods";
	} else if (appId == 1942280) {
		url = @"https://www.nexusmods.com/brotato/mods";
	} else if (appId == 2868860) {
		url = @"https://www.nexusmods.com/cardsurvivalfantasyforest/mods";
	}
	return present_open_prompt(@"打开 Nexus Mods？", url);
}

// =========================================================================
// ARMux-Grade Dual-Origin Ed25519 Self-Updater (CNB Domestic Mirror + GitHub)
// =========================================================================
static os_unfair_lock gUpdaterLock = OS_UNFAIR_LOCK_INIT;
static char gUpdaterStateJson[2048] = "{\"state\":\"idle\"}";
static bool gUpdaterBusy = false;

static void set_updater_json(NSDictionary *dict) {
	NSData *d = [NSJSONSerialization dataWithJSONObject:dict options:0 error:nil];
	NSString *s = d ? [[NSString alloc] initWithData:d encoding:NSUTF8StringEncoding] : @"{\"state\":\"error\"}";
	os_unfair_lock_lock(&gUpdaterLock);
	strlcpy(gUpdaterStateJson, s.UTF8String, sizeof(gUpdaterStateJson));
	os_unfair_lock_unlock(&gUpdaterLock);
}

static NSData *sync_http_get(NSURL *url, NSTimeInterval timeoutSec, NSInteger *outStatus) {
	if (!url) return nil;
	dispatch_semaphore_t sem = dispatch_semaphore_create(0);
	__block NSData *resultData = nil;
	__block NSInteger status = 0;
	NSURLSessionConfiguration *cfg = [NSURLSessionConfiguration ephemeralSessionConfiguration];
	cfg.timeoutIntervalForRequest = timeoutSec;
	cfg.timeoutIntervalForResource = timeoutSec + 2.0;
	NSURLSession *session = [NSURLSession sessionWithConfiguration:cfg];
	NSMutableURLRequest *req = [NSMutableURLRequest requestWithURL:url];
	[req setValue:@"SteaMux-Updater/1.0" forHTTPHeaderField:@"User-Agent"];
	[[session dataTaskWithRequest:req completionHandler:^(NSData *data, NSURLResponse *resp, NSError *err) {
		if (!err && [resp isKindOfClass:NSHTTPURLResponse.class]) {
			status = ((NSHTTPURLResponse *)resp).statusCode;
			if (status >= 200 && status < 300) {
				resultData = data;
			}
		}
		dispatch_semaphore_signal(sem);
	}] resume];
	[session finishTasksAndInvalidate];
	dispatch_semaphore_wait(sem, dispatch_time(DISPATCH_TIME_NOW, (int64_t)((timeoutSec + 3.0) * NSEC_PER_SEC)));
	if (outStatus) *outStatus = status;
	return resultData;
}

static bool verify_manifest_dict(NSDictionary *m, NSString **outVer, NSInteger *outBuild, NSString **outTag, NSString **outIpaSha, NSInteger *outIpaSize) {
	if (![m isKindOfClass:NSDictionary.class]) return false;
	NSString *ver = [m[@"version"] isKindOfClass:NSString.class] ? m[@"version"] : nil;
	NSNumber *buildNum = [m[@"build_number"] isKindOfClass:NSNumber.class] ? m[@"build_number"] : nil;
	NSString *tag = [m[@"release_tag"] isKindOfClass:NSString.class] ? m[@"release_tag"] : nil;
	NSString *sigHex = [m[@"manifest_sig_ed25519"] isKindOfClass:NSString.class] ? m[@"manifest_sig_ed25519"] : nil;
	NSDictionary *assets = [m[@"assets"] isKindOfClass:NSDictionary.class] ? m[@"assets"] : nil;
	NSDictionary *apk = [assets[@"android_apk"] isKindOfClass:NSDictionary.class] ? assets[@"android_apk"] : nil;
	NSDictionary *ipa = [assets[@"ios_ipa"] isKindOfClass:NSDictionary.class] ? assets[@"ios_ipa"] : nil;
	if (!ver || !buildNum || !tag || !sigHex || !apk || !ipa) return false;

	NSString *apkName = [apk[@"name"] isKindOfClass:NSString.class] ? apk[@"name"] : nil;
	NSNumber *apkSize = [apk[@"size_bytes"] isKindOfClass:NSNumber.class] ? apk[@"size_bytes"] : nil;
	NSString *apkSha = [apk[@"sha256"] isKindOfClass:NSString.class] ? [apk[@"sha256"] lowercaseString] : nil;
	NSString *ipaName = [ipa[@"name"] isKindOfClass:NSString.class] ? ipa[@"name"] : nil;
	NSNumber *ipaSize = [ipa[@"size_bytes"] isKindOfClass:NSNumber.class] ? ipa[@"size_bytes"] : nil;
	NSString *ipaSha = [ipa[@"sha256"] isKindOfClass:NSString.class] ? [ipa[@"sha256"] lowercaseString] : nil;
	if (!apkName || !apkSize || !apkSha || !ipaName || !ipaSize || !ipaSha) return false;

	uint8_t sigBytes[64], pubBytes[32];
	if (!steamux_ed25519::hex_to_bytes(sigHex.UTF8String, sigBytes, 64)) return false;
	if (!steamux_ed25519::hex_to_bytes(kPinnedEd25519PubHex, pubBytes, 32)) return false;

	NSString *canonical = [NSString stringWithFormat:@"SteaMuxManifestV1|%@|%lld|%@|%@|%lld|%@|%@|%lld|%@",
		ver, buildNum.longLongValue, tag,
		apkName, apkSize.longLongValue, apkSha,
		ipaName, ipaSize.longLongValue, ipaSha];
	NSData *msgData = [canonical dataUsingEncoding:NSUTF8StringEncoding];
	if (!steamux_ed25519::verify_detached(sigBytes, (const uint8_t *)msgData.bytes, msgData.length, pubBytes)) {
		return false;
	}
	if (outVer) *outVer = ver;
	if (outBuild) *outBuild = buildNum.integerValue;
	if (outTag) *outTag = tag;
	if (outIpaSha) *outIpaSha = ipaSha;
	if (outIpaSize) *outIpaSize = ipaSize.integerValue;
	return true;
}

extern "C" __attribute__((used, visibility("default"))) void sts2_updater_check_start(void) {
	os_unfair_lock_lock(&gUpdaterLock);
	if (gUpdaterBusy) {
		os_unfair_lock_unlock(&gUpdaterLock);
		return;
	}
	gUpdaterBusy = true;
	os_unfair_lock_unlock(&gUpdaterLock);

	set_updater_json(@{@"state": @"checking"});

	dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{
		@autoreleasepool {
			NSDictionary *info = NSBundle.mainBundle.infoDictionary;
			NSInteger currentBuild = [info[@"CFBundleVersion"] integerValue];
			NSString *currentVer = info[@"CFBundleShortVersionString"] ?: @"1.0.1";

			// 1. Discover latest release tag via GitHub Releases API or jsDelivr CDN tag index (instant in mainland China!)
			NSMutableArray<NSString *> *candidateTags = [NSMutableArray array];
			NSData *ghLatest = sync_http_get([NSURL URLWithString:@"https://api.github.com/repos/xinna2001/steamux/releases/latest"], 3.0, NULL);
			if (ghLatest) {
				NSDictionary *obj = [NSJSONSerialization JSONObjectWithData:ghLatest options:0 error:nil];
				if ([obj isKindOfClass:NSDictionary.class] && [obj[@"tag_name"] isKindOfClass:NSString.class]) {
					[candidateTags addObject:obj[@"tag_name"]];
				}
			}
			NSData *jsd = sync_http_get([NSURL URLWithString:@"https://data.jsdelivr.com/v1/package/gh/xinna2001/steamux"], 3.5, NULL);
			if (jsd) {
				NSDictionary *obj = [NSJSONSerialization JSONObjectWithData:jsd options:0 error:nil];
				if ([obj isKindOfClass:NSDictionary.class] && [obj[@"versions"] isKindOfClass:NSArray.class]) {
					for (id v in (NSArray *)obj[@"versions"]) {
						if ([v isKindOfClass:NSString.class]) {
							NSString *vs = (NSString *)v;
							NSString *t = [vs hasPrefix:@"v"] ? vs : [@"v" stringByAppendingString:vs];
							if (![candidateTags containsObject:t]) [candidateTags addObject:t];
							if (candidateTags.count >= 4) break;
						}
					}
				}
			}

			NSString *verifiedVer = nil;
			NSString *verifiedTag = nil;
			NSString *verifiedSha = nil;
			NSInteger verifiedBuild = 0;
			NSInteger verifiedSize = 0;
			bool cnbVerifiedOk = false;
			bool ghVerifiedOk = false;

			// Try CNB Domestic Mirror + GitHub Releases for each candidate tag; ONLY select an origin whose
			// manifest fetch actually returned HTTP 200 AND passed Ed25519 signature verification!
			NSMutableArray<NSDictionary *> *manifestUrls = [NSMutableArray array];
			for (NSString *t in candidateTags) {
				[manifestUrls addObject:@{@"url": [NSString stringWithFormat:@"https://cnb.cool/xinna2001/steamux/-/releases/download/%@/release-manifest.json", t], @"cnb": @YES}];
				[manifestUrls addObject:@{@"url": [NSString stringWithFormat:@"https://github.com/xinna2001/steamux/releases/download/%@/release-manifest.json", t], @"cnb": @NO}];
			}
			[manifestUrls addObject:@{@"url": @"https://github.com/xinna2001/steamux/releases/latest/download/release-manifest.json", @"cnb": @NO}];

			for (NSDictionary *entry in manifestUrls) {
				NSInteger httpStatus = 0;
				NSData *mData = sync_http_get([NSURL URLWithString:entry[@"url"]], 4.5, &httpStatus);
				if (!mData || httpStatus != 200) continue;
				NSDictionary *mDict = [NSJSONSerialization JSONObjectWithData:mData options:0 error:nil];
				NSString *v = nil, *tg = nil, *sh = nil;
				NSInteger b = 0, sz = 0;
				if (verify_manifest_dict(mDict, &v, &b, &tg, &sh, &sz)) {
					if (b > verifiedBuild) {
						verifiedVer = v;
						verifiedBuild = b;
						verifiedTag = tg;
						verifiedSha = sh;
						verifiedSize = sz;
						if ([entry[@"cnb"] boolValue]) {
							cnbVerifiedOk = true;
						} else {
							ghVerifiedOk = true;
						}
					}
					break;
				}
			}

			if (!verifiedVer) {
				set_updater_json(@{
					@"state": @"error",
					@"currentVersion": currentVer,
					@"message": @"暂时无法连接更新源，请检查网络后重试"
				});
			} else {
				bool hasUpdate = (verifiedBuild > currentBuild);
				// Only mark CNB available if its own manifest returns HTTP 200 AND passes Ed25519 signature check for this exact release!
				if (hasUpdate && !cnbVerifiedOk && verifiedTag.length > 0) {
					NSInteger cnbStatus = 0;
					NSString *cnbManifest = [NSString stringWithFormat:@"https://cnb.cool/xinna2001/steamux/-/releases/download/%@/release-manifest.json", verifiedTag];
					NSData *cnbData = sync_http_get([NSURL URLWithString:cnbManifest], 2.5, &cnbStatus);
					if (cnbData && cnbStatus == 200) {
						NSDictionary *cnbDict = [NSJSONSerialization JSONObjectWithData:cnbData options:0 error:nil];
						NSString *cv = nil, *ctg = nil, *csh = nil;
						NSInteger cb = 0, csz = 0;
						if (verify_manifest_dict(cnbDict, &cv, &cb, &ctg, &csh, &csz) &&
						    cb == verifiedBuild && [ctg isEqualToString:verifiedTag]) {
							cnbVerifiedOk = true;
						}
					}
				}
				bool preferCnb = cnbVerifiedOk;
				set_updater_json(@{
					@"state": @"ready",
					@"hasUpdate": @(hasUpdate),
					@"currentVersion": currentVer,
					@"latestVersion": verifiedVer,
					@"releaseTag": verifiedTag,
					@"ipaSha256": verifiedSha,
					@"ipaSize": @(verifiedSize),
					@"preferCnb": @(preferCnb),
					@"cnbVerified": @(cnbVerifiedOk),
					@"ghVerified": @(ghVerifiedOk),
					@"routeLabel": preferCnb ? @"CNB 国内极速源" : @"GitHub 官方源"
				});
			}

			os_unfair_lock_lock(&gUpdaterLock);
			gUpdaterBusy = false;
			os_unfair_lock_unlock(&gUpdaterLock);
		}
	});
}

extern "C" __attribute__((used, visibility("default"))) const char *sts2_updater_poll_json(void) {
	static char copyBuf[2048];
	os_unfair_lock_lock(&gUpdaterLock);
	strlcpy(copyBuf, gUpdaterStateJson, sizeof(copyBuf));
	os_unfair_lock_unlock(&gUpdaterLock);
	return copyBuf;
}

extern "C" __attribute__((used, visibility("default"))) int sts2_updater_install_sidestore(const char *tagUtf8, int useCnb) {
	if (!NSThread.isMainThread || !tagUtf8 || !tagUtf8[0]) return 0;
	NSString *tag = [NSString stringWithUTF8String:tagUtf8];
	// Strictly serve com.xinna.steamux.ipa so SideStore's default 'Verify App Bundle IDs' passes seamlessly!
	NSString *ipaUrl = useCnb
		? [NSString stringWithFormat:@"https://cnb.cool/xinna2001/steamux/-/releases/download/%@/com.xinna.steamux.ipa", tag]
		: [NSString stringWithFormat:@"https://github.com/xinna2001/steamux/releases/download/%@/com.xinna.steamux.ipa", tag];

	NSMutableCharacterSet *allowed = [[NSCharacterSet URLQueryAllowedCharacterSet] mutableCopy];
	[allowed removeCharactersInString:@"&+=?"];
	NSString *encoded = [ipaUrl stringByAddingPercentEncodingWithAllowedCharacters:allowed];

	NSURL *sideProbe = [NSURL URLWithString:@"sidestore://"];
	NSURL *sideInstall = [NSURL URLWithString:[NSString stringWithFormat:@"sidestore://install?url=%@", encoded]];
	if (sideProbe && sideInstall && [UIApplication.sharedApplication canOpenURL:sideProbe]) {
		[UIApplication.sharedApplication openURL:sideInstall options:@{} completionHandler:nil];
		return 1;
	}
	NSURL *altProbe = [NSURL URLWithString:@"altstore://"];
	NSURL *altInstall = [NSURL URLWithString:[NSString stringWithFormat:@"altstore://install?url=%@", encoded]];
	if (altProbe && altInstall && [UIApplication.sharedApplication canOpenURL:altProbe]) {
		[UIApplication.sharedApplication openURL:altInstall options:@{} completionHandler:nil];
		return 2;
	}
	// Fallback: prompt to download IPA directly in browser for manual SideStore '+' import
	present_open_prompt(@"未检测到 SideStore 跳转，是否在浏览器下载更新包？", ipaUrl);
	return 3;
}

extern "C" __attribute__((used, visibility("default"))) int sts2_network_is_cellular(void) {
	const char *forced = getenv("STEAMUX_FORCE_CELLULAR");
	if (forced && forced[0] == '1') return 1;
	if (forced && forced[0] == '0') return 0;

	struct ifaddrs *interfaces = NULL;
	if (getifaddrs(&interfaces) != 0 || !interfaces) {
		return 0;
	}
	bool hasActiveWifi = false;
	bool hasActiveCellular = false;
	for (struct ifaddrs *ifa = interfaces; ifa != NULL; ifa = ifa->ifa_next) {
		if (!ifa->ifa_name || !ifa->ifa_addr) continue;
		unsigned int flags = ifa->ifa_flags;
		if ((flags & IFF_UP) == 0 || (flags & IFF_RUNNING) == 0 || (flags & IFF_LOOPBACK) != 0) continue;
		sa_family_t fam = ifa->ifa_addr->sa_family;
		if (fam != AF_INET && fam != AF_INET6) continue;
		if (fam == AF_INET6) {
			const struct sockaddr_in6 *sin6 = (const struct sockaddr_in6 *)ifa->ifa_addr;
			if (IN6_IS_ADDR_LINKLOCAL(&sin6->sin6_addr)) continue;
		}
		if (strncmp(ifa->ifa_name, "en", 2) == 0) {
			hasActiveWifi = true;
		} else if (strncmp(ifa->ifa_name, "pdp_ip", 6) == 0) {
			hasActiveCellular = true;
		}
	}
	freeifaddrs(interfaces);
	return (hasActiveCellular && !hasActiveWifi) ? 1 : 0;
}

__attribute__((used)) static void *volatile gLinkPromptExports[] = {
	(void *)&sts2_request_steam_profile,
	(void *)&sts2_request_store_page,
	(void *)&sts2_request_releases_page,
	(void *)&sts2_request_app_store_page,
	(void *)&sts2_request_nexus_mods_page,
	(void *)&sts2_updater_check_start,
	(void *)&sts2_updater_poll_json,
	(void *)&sts2_updater_install_sidestore,
	(void *)&sts2_network_is_cellular
};
