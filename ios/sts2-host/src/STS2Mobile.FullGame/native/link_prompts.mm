#import <UIKit/UIKit.h>
#import <WebKit/WebKit.h>
#include <os/lock.h>
#include <dlfcn.h>
#include <ifaddrs.h>
#include <net/if.h>
#include <arpa/inet.h>
#include <netinet/in.h>
#include <sys/socket.h>
#include <stdlib.h>
#include <string.h>
#include "ed25519_verify.h"

extern UIViewController *STS2TopViewController(void);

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
			NSString *currentVer = info[@"CFBundleShortVersionString"] ?: @"1.0.2";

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

// =========================================================================
// Live iOS Keyboard Occlusion Observer (including Chinese IME candidate bar)
// =========================================================================
static os_unfair_lock gKeyboardLock = OS_UNFAIR_LOCK_INIT;
static double gKeyboardBottomFraction = 0.0;
static bool gKeyboardObserverInstalled = false;

static void update_keyboard_frame_from_note(NSNotification *note, bool hiding) {
	double fraction = 0.0;
	if (!hiding && note.userInfo) {
		NSValue *endVal = note.userInfo[UIKeyboardFrameEndUserInfoKey];
		if (endVal) {
			CGRect screenRect = endVal.CGRectValue;
			UIWindow *keyWin = nil;
			for (UIScene *scene in UIApplication.sharedApplication.connectedScenes) {
				if (![scene isKindOfClass:UIWindowScene.class]) continue;
				for (UIWindow *w in ((UIWindowScene *)scene).windows) {
					if (w.isKeyWindow) { keyWin = w; break; }
				}
				if (keyWin) break;
			}
			CGRect bounds = keyWin ? keyWin.bounds : UIScreen.mainScreen.bounds;
			CGRect local = keyWin ? [keyWin convertRect:screenRect fromWindow:nil] : screenRect;
			if (bounds.size.height > 1.0) {
				double covered = bounds.size.height - local.origin.y;
				if (covered > 0.0) {
					fraction = covered / bounds.size.height;
					if (fraction > 0.78) fraction = 0.78;
				}
			}
		}
	}
	os_unfair_lock_lock(&gKeyboardLock);
	gKeyboardBottomFraction = fraction;
	os_unfair_lock_unlock(&gKeyboardLock);
}

static void ensure_keyboard_observer_on_main(void) {
	if (gKeyboardObserverInstalled) return;
	gKeyboardObserverInstalled = true;
	NSNotificationCenter *nc = NSNotificationCenter.defaultCenter;
	[nc addObserverForName:UIKeyboardWillChangeFrameNotification object:nil queue:NSOperationQueue.mainQueue usingBlock:^(NSNotification *n) {
		update_keyboard_frame_from_note(n, false);
	}];
	[nc addObserverForName:UIKeyboardDidChangeFrameNotification object:nil queue:NSOperationQueue.mainQueue usingBlock:^(NSNotification *n) {
		update_keyboard_frame_from_note(n, false);
	}];
	[nc addObserverForName:UIKeyboardWillHideNotification object:nil queue:NSOperationQueue.mainQueue usingBlock:^(NSNotification *n) {
		update_keyboard_frame_from_note(n, true);
	}];
}

__attribute__((constructor)) static void init_steamux_keyboard_observer(void) {
	dispatch_async(dispatch_get_main_queue(), ^{
		ensure_keyboard_observer_on_main();
	});
}

extern "C" __attribute__((used, visibility("default"))) double sts2_keyboard_bottom_fraction(void) {
	const char *forced = getenv("STEAMUX_TEST_KEYBOARD_FRACTION");
	if (forced && forced[0]) {
		double v = atof(forced);
		if (v >= 0.0 && v <= 0.78) return v;
	}
	if (NSThread.isMainThread && !gKeyboardObserverInstalled) {
		ensure_keyboard_observer_on_main();
	}
	os_unfair_lock_lock(&gKeyboardLock);
	double val = gKeyboardBottomFraction;
	os_unfair_lock_unlock(&gKeyboardLock);
	return val;
}

// =========================================================================
// In-App Nexus Mods Web Sheet (SSO Auth + One-Tap nxm:// & ZIP Interceptor)
// =========================================================================
static os_unfair_lock gNexusWebLock = OS_UNFAIR_LOCK_INIT;
static char gNexusWebStateJson[4096] = "{\"state\":\"idle\"}";
static UIViewController *gNexusWebSheetVC = nil;

static void set_nexus_web_json(NSDictionary *dict) {
	NSData *d = [NSJSONSerialization dataWithJSONObject:dict options:0 error:nil];
	NSString *s = d ? [[NSString alloc] initWithData:d encoding:NSUTF8StringEncoding] : @"{\"state\":\"error\"}";
	os_unfair_lock_lock(&gNexusWebLock);
	strlcpy(gNexusWebStateJson, s.UTF8String, sizeof(gNexusWebStateJson));
	os_unfair_lock_unlock(&gNexusWebLock);
}

static void dismiss_nexus_web_sheet(bool markCancelledIfOpen) {
	dispatch_block_t block = ^{
		if (gNexusWebSheetVC) {
			UIViewController *vc = gNexusWebSheetVC;
			gNexusWebSheetVC = nil;
			[vc dismissViewControllerAnimated:YES completion:nil];
		}
		if (markCancelledIfOpen) {
			os_unfair_lock_lock(&gNexusWebLock);
			bool stillOpen = (strstr(gNexusWebStateJson, "\"state\":\"open\"") != NULL);
			os_unfair_lock_unlock(&gNexusWebLock);
			if (stillOpen) {
				set_nexus_web_json(@{@"state": @"cancelled"});
			}
		}
	};
	if (NSThread.isMainThread) block();
	else dispatch_async(dispatch_get_main_queue(), block);
}

@interface STS2NexusWebCoordinator : NSObject <WKNavigationDelegate, UIAdaptivePresentationControllerDelegate>
@property (nonatomic, weak) WKWebView *webView;
@end

@implementation STS2NexusWebCoordinator

- (void)closeTapped {
	dismiss_nexus_web_sheet(true);
}

- (void)presentationControllerDidDismiss:(UIPresentationController *)presentationController {
	(void)presentationController;
	gNexusWebSheetVC = nil;
	dismiss_nexus_web_sheet(true);
}

- (void)downloadArchiveURL:(NSURL *)url {
	if (!url) return;
	set_nexus_web_json(@{@"state": @"downloading"});
	WKWebView *wv = self.webView;
	void (^runDownload)(NSArray<NSHTTPCookie *> *) = ^(NSArray<NSHTTPCookie *> *cookies) {
		NSURLSessionConfiguration *cfg = [NSURLSessionConfiguration ephemeralSessionConfiguration];
		cfg.timeoutIntervalForRequest = 30.0;
		cfg.timeoutIntervalForResource = 300.0;
		for (NSHTTPCookie *c in cookies) {
			[cfg.HTTPCookieStorage setCookie:c];
		}
		NSURLSession *sess = [NSURLSession sessionWithConfiguration:cfg];
		NSMutableURLRequest *req = [NSMutableURLRequest requestWithURL:url];
		[req setValue:@"Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) SteaMux/1.0" forHTTPHeaderField:@"User-Agent"];
		[[sess downloadTaskWithRequest:req completionHandler:^(NSURL *tmpLoc, NSURLResponse *resp, NSError *err) {
			NSInteger code = [resp isKindOfClass:NSHTTPURLResponse.class] ? ((NSHTTPURLResponse *)resp).statusCode : 200;
			if (!err && tmpLoc && code >= 200 && code < 300) {
				NSString *dstName = [NSString stringWithFormat:@"nexus-mod-%@.zip", NSUUID.UUID.UUIDString];
				NSString *dstPath = [NSTemporaryDirectory() stringByAppendingPathComponent:dstName];
				[NSFileManager.defaultManager removeItemAtPath:dstPath error:nil];
				if ([NSFileManager.defaultManager moveItemAtPath:tmpLoc.path toPath:dstPath error:nil]) {
					set_nexus_web_json(@{@"state": @"file", @"path": dstPath});
					dismiss_nexus_web_sheet(false);
					return;
				}
			}
			set_nexus_web_json(@{@"state": @"error", @"message": err.localizedDescription ?: @"模组下载未完成"});
			dismiss_nexus_web_sheet(false);
		}] resume];
		[sess finishTasksAndInvalidate];
	};
	if (wv) {
		[wv.configuration.websiteDataStore.httpCookieStore getAllCookies:runDownload];
	} else {
		runDownload(@[]);
	}
}

- (void)webView:(WKWebView *)webView decidePolicyForNavigationAction:(WKNavigationAction *)navigationAction decisionHandler:(void (^)(WKNavigationActionPolicy))decisionHandler {
	(void)webView;
	NSURL *url = navigationAction.request.URL;
	NSString *scheme = url.scheme.lowercaseString;
	if ([scheme isEqualToString:@"nxm"]) {
		set_nexus_web_json(@{@"state": @"nxm", @"nxm": url.absoluteString ?: @""});
		decisionHandler(WKNavigationActionPolicyCancel);
		dismiss_nexus_web_sheet(false);
		return;
	}
	NSString *pathLow = url.path.lowercaseString ?: @"";
	if ([pathLow hasSuffix:@".zip"] && ([url.host.lowercaseString containsString:@"nexus-cdn.com"] || [url.host.lowercaseString containsString:@"nexusmods.com"])) {
		decisionHandler(WKNavigationActionPolicyCancel);
		[self downloadArchiveURL:url];
		return;
	}
	decisionHandler(WKNavigationActionPolicyAllow);
}

- (void)webView:(WKWebView *)webView decidePolicyForNavigationResponse:(WKNavigationResponse *)navigationResponse decisionHandler:(void (^)(WKNavigationResponsePolicy))decisionHandler {
	(void)webView;
	NSString *mime = navigationResponse.response.MIMEType.lowercaseString ?: @"";
	NSURL *url = navigationResponse.response.URL;
	NSString *pathLow = url.path.lowercaseString ?: @"";
	bool isArchive = [mime containsString:@"zip"] || [mime isEqualToString:@"application/octet-stream"] || [pathLow hasSuffix:@".zip"];
	if (!navigationResponse.canShowMIMEType || isArchive) {
		decisionHandler(WKNavigationResponsePolicyCancel);
		[self downloadArchiveURL:url];
		return;
	}
	decisionHandler(WKNavigationResponsePolicyAllow);
}

- (void)webView:(WKWebView *)webView didFailProvisionalNavigation:(WKNavigation *)navigation withError:(NSError *)error {
	(void)webView;
	(void)navigation;
	if (!error || error.code == NSURLErrorCancelled) return;
	set_nexus_web_json(@{@"state": @"error", @"message": @"连不上 Nexus Mods，请检查网络"});
	dismiss_nexus_web_sheet(false);
}

@end

static STS2NexusWebCoordinator *gNexusCoordinator = nil;

extern "C" __attribute__((used, visibility("default"))) int sts2_nexus_web_open(const char *urlUtf8, const char *titleUtf8) {
	if (!NSThread.isMainThread || !urlUtf8 || !urlUtf8[0]) return 0;
	static dispatch_once_t onceToken;
	dispatch_once(&onceToken, ^{
		dlopen("/System/Library/Frameworks/WebKit.framework/WebKit", RTLD_LAZY);
	});
	Class wkClass = NSClassFromString(@"WKWebView");
	Class wkCfgClass = NSClassFromString(@"WKWebViewConfiguration");
	NSURL *targetUrl = [NSURL URLWithString:[NSString stringWithUTF8String:urlUtf8]];
	UIViewController *top = STS2TopViewController();
	if (!wkClass || !wkCfgClass || !targetUrl || !top) return 0;

	dismiss_nexus_web_sheet(false);
	set_nexus_web_json(@{@"state": @"open"});

	UIViewController *sheetVC = [[UIViewController alloc] init];
	sheetVC.view.backgroundColor = [UIColor colorWithRed:11.0/255.0 green:18.0/255.0 blue:28.0/255.0 alpha:1.0];
	sheetVC.modalPresentationStyle = UIModalPresentationPageSheet;

	gNexusCoordinator = [[STS2NexusWebCoordinator alloc] init];
	sheetVC.presentationController.delegate = gNexusCoordinator;

	UIView *bar = [[UIView alloc] init];
	bar.translatesAutoresizingMaskIntoConstraints = NO;
	bar.backgroundColor = [UIColor colorWithRed:13.0/255.0 green:20.0/255.0 blue:30.0/255.0 alpha:1.0];
	[sheetVC.view addSubview:bar];

	UILabel *titleLbl = [[UILabel alloc] init];
	titleLbl.translatesAutoresizingMaskIntoConstraints = NO;
	titleLbl.text = (titleUtf8 && titleUtf8[0]) ? [NSString stringWithUTF8String:titleUtf8] : @"Nexus Mods";
	titleLbl.textColor = [UIColor colorWithRed:248.0/255.0 green:250.0/255.0 blue:252.0/255.0 alpha:1.0];
	titleLbl.font = [UIFont boldSystemFontOfSize:16.0];
	[bar addSubview:titleLbl];

	UIButton *closeBtn = [UIButton buttonWithType:UIButtonTypeSystem];
	closeBtn.translatesAutoresizingMaskIntoConstraints = NO;
	[closeBtn setTitle:@"关闭" forState:UIControlStateNormal];
	[closeBtn setTitleColor:[UIColor colorWithRed:148.0/255.0 green:163.0/255.0 blue:184.0/255.0 alpha:1.0] forState:UIControlStateNormal];
	closeBtn.titleLabel.font = [UIFont systemFontOfSize:15.0 weight:UIFontWeightSemibold];
	[closeBtn addTarget:gNexusCoordinator action:@selector(closeTapped) forControlEvents:UIControlEventTouchUpInside];
	[bar addSubview:closeBtn];

	WKWebViewConfiguration *wkCfg = (WKWebViewConfiguration *)[[wkCfgClass alloc] init];
	WKWebView *wv = [(WKWebView *)[wkClass alloc] initWithFrame:CGRectZero configuration:wkCfg];
	wv.translatesAutoresizingMaskIntoConstraints = NO;
	wv.opaque = NO;
	wv.backgroundColor = sheetVC.view.backgroundColor;
	wv.navigationDelegate = gNexusCoordinator;
	gNexusCoordinator.webView = wv;
	[sheetVC.view addSubview:wv];

	UILayoutGuide *safe = sheetVC.view.safeAreaLayoutGuide;
	[NSLayoutConstraint activateConstraints:@[
		[bar.topAnchor constraintEqualToAnchor:safe.topAnchor],
		[bar.leadingAnchor constraintEqualToAnchor:sheetVC.view.leadingAnchor],
		[bar.trailingAnchor constraintEqualToAnchor:sheetVC.view.trailingAnchor],
		[bar.heightAnchor constraintEqualToConstant:52.0],
		[titleLbl.centerYAnchor constraintEqualToAnchor:bar.centerYAnchor],
		[titleLbl.leadingAnchor constraintEqualToAnchor:bar.leadingAnchor constant:18.0],
		[closeBtn.centerYAnchor constraintEqualToAnchor:bar.centerYAnchor],
		[closeBtn.trailingAnchor constraintEqualToAnchor:bar.trailingAnchor constant:-14.0],
		[closeBtn.widthAnchor constraintGreaterThanOrEqualToConstant:52.0],
		[closeBtn.heightAnchor constraintGreaterThanOrEqualToConstant:44.0],
		[wv.topAnchor constraintEqualToAnchor:bar.bottomAnchor],
		[wv.leadingAnchor constraintEqualToAnchor:sheetVC.view.leadingAnchor],
		[wv.trailingAnchor constraintEqualToAnchor:sheetVC.view.trailingAnchor],
		[wv.bottomAnchor constraintEqualToAnchor:sheetVC.view.bottomAnchor],
	]];

	[wv loadRequest:[NSURLRequest requestWithURL:targetUrl]];
	gNexusWebSheetVC = sheetVC;
	[top presentViewController:sheetVC animated:YES completion:nil];
	return 1;
}

extern "C" __attribute__((used, visibility("default"))) const char *sts2_nexus_web_poll_json(int consumeTerminal) {
	static char outBuf[4096];
	os_unfair_lock_lock(&gNexusWebLock);
	strlcpy(outBuf, gNexusWebStateJson, sizeof(outBuf));
	if (consumeTerminal &&
	    strstr(gNexusWebStateJson, "\"state\":\"open\"") == NULL &&
	    strstr(gNexusWebStateJson, "\"state\":\"downloading\"") == NULL &&
	    strstr(gNexusWebStateJson, "\"state\":\"idle\"") == NULL) {
		strlcpy(gNexusWebStateJson, "{\"state\":\"idle\"}", sizeof(gNexusWebStateJson));
	}
	os_unfair_lock_unlock(&gNexusWebLock);
	return outBuf;
}

extern "C" __attribute__((used, visibility("default"))) void sts2_nexus_web_close(void) {
	dismiss_nexus_web_sheet(false);
	set_nexus_web_json(@{@"state": @"idle"});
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
	(void *)&sts2_network_is_cellular,
	(void *)&sts2_keyboard_bottom_fraction,
	(void *)&sts2_nexus_web_open,
	(void *)&sts2_nexus_web_poll_json,
	(void *)&sts2_nexus_web_close
};
