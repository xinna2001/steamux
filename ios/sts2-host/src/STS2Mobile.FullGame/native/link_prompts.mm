#import <UIKit/UIKit.h>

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
			[prompt addAction:[UIAlertAction actionWithTitle:@"Cancel" style:UIAlertActionStyleCancel handler:nil]];
			[prompt addAction:[UIAlertAction actionWithTitle:@"Open" style:UIAlertActionStyleDefault handler:^(UIAlertAction *) {
				[UIApplication.sharedApplication openURL:[NSURL URLWithString:address] options:@{} completionHandler:nil];
			}]];
			[presenter presentViewController:prompt animated:YES completion:nil];
			return 1;
		}
	}
	return 0;
}

extern "C" __attribute__((used, visibility("default"))) int sts2_request_steam_profile(uint64_t steamId) {
	return present_open_prompt(@"Open Steam profile?",
		[NSString stringWithFormat:@"https://steamcommunity.com/profiles/%llu", (unsigned long long)steamId]);
}

// The game's page on the Steam Store, from the launcher's About screen.
extern "C" __attribute__((used, visibility("default"))) int sts2_request_store_page(void) {
	return present_open_prompt(@"Open the Steam Store?", @"https://store.steampowered.com/app/2868840/");
}

// The app's releases on GitHub, from the launcher's About screen.
extern "C" __attribute__((used, visibility("default"))) int sts2_request_releases_page(void) {
	return present_open_prompt(@"Open GitHub?", @"https://github.com/xinna2001/steamux/releases");
}

extern "C" __attribute__((used, visibility("default"))) int sts2_request_app_store_page(uint32_t appId) {
	return present_open_prompt(@"前往 Steam 商店？",
		[NSString stringWithFormat:@"https://store.steampowered.com/app/%u/", (unsigned int)appId]);
}

extern "C" __attribute__((used, visibility("default"))) int sts2_request_nexus_mods_page(uint32_t appId) {
	NSString *url = @"https://www.nexusmods.com/games/slaythespire2/mods";
	if (appId == 413150) {
		url = @"https://www.nexusmods.com/stardewvalley/mods";
	} else if (appId == 2868860) {
		url = @"https://www.nexusmods.com/cardsurvivalfantasyforest/mods";
	}
	return present_open_prompt(@"打开 Nexus Mods？", url);
}
