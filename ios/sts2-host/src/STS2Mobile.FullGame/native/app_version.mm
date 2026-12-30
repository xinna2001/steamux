#import <Foundation/Foundation.h>
#import <CoreText/CoreText.h>
#include <string.h>

// The version and build iOS has for the app, tab separated, from the Info.plist the build wrote (the release workflow sets both).
extern "C" __attribute__((used, visibility("default"))) const char *sts2_app_version(void) {
	static char text[128];
	static dispatch_once_t once;
	dispatch_once(&once, ^{
		NSDictionary *info = NSBundle.mainBundle.infoDictionary;
		NSString *version = info[@"CFBundleShortVersionString"] ?: @"";
		NSString *build = info[@"CFBundleVersion"] ?: @"";
		strlcpy(text, [NSString stringWithFormat:@"%@\t%@", version, build].UTF8String, sizeof text);
	});
	return text;
}

// Resolves the exact readable iOS / macOS system Chinese font path (PingFang SC) via CoreText so Godot's FontFile.LoadDynamicFont
// renders 100% crisp native Apple Chinese typography on device and Simulator without relying on Godot's unimplemented OS_IOS SystemFont.
extern "C" __attribute__((used, visibility("default"))) const char *sts2_cjk_font_path(void) {
	static char pathBuf[1024];
	static dispatch_once_t once;
	dispatch_once(&once, ^{
		pathBuf[0] = '\0';
		@autoreleasepool {
			NSString *sample = @"杀戮尖塔星露谷物语土豆兄弟游戏库设置";
			CTFontRef base = CTFontCreateUIFontForLanguage(kCTFontUIFontSystem, 16.0, CFSTR("zh-Hans"));
			if (!base) {
				base = CTFontCreateWithName(CFSTR("PingFangSC-Regular"), 16.0, NULL);
			}
			if (base) {
				CTFontRef cjk = CTFontCreateForString(base, (__bridge CFStringRef)sample, CFRangeMake(0, (CFIndex)sample.length));
				CFRelease(base);
				if (cjk) {
					CFURLRef url = (CFURLRef)CTFontCopyAttribute(cjk, kCTFontURLAttribute);
					CFRelease(cjk);
					if (url) {
						NSString *p = [(__bridge NSURL *)url path];
						CFRelease(url);
						if (p.length > 0 && [NSFileManager.defaultManager isReadableFileAtPath:p]) {
							strlcpy(pathBuf, p.UTF8String, sizeof pathBuf);
							return;
						}
					}
				}
			}
			NSArray<NSString *> *fallbacks = @[
				@"/System/Library/Fonts/LanguageSupport/PingFang.ttc",
				@"/System/Library/Fonts/PingFang.ttc",
				@"/System/Library/Fonts/Core/PingFang.ttc",
				@"/System/Library/Fonts/CoreUI/PingFang.ttc",
				@"/System/Library/Fonts/STHeiti Medium.ttc",
				@"/System/Library/Fonts/STHeiti Light.ttc"
			];
			for (NSString *cand in fallbacks) {
				if ([NSFileManager.defaultManager isReadableFileAtPath:cand]) {
					strlcpy(pathBuf, cand.UTF8String, sizeof pathBuf);
					return;
				}
			}
		}
	});
	return pathBuf;
}

__attribute__((used)) static void *volatile gAppVersionExports[] = {
	(void *)&sts2_app_version, (void *)&sts2_cjk_font_path
};
