// Some phones stop presenting Metal frames during shader compilation, even though
// the main loop keeps running. UIKit can still show progress and handle a tap.
// Keep this independent of the engine's draw queue until the next launch.
#include <dlfcn.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>
#import <UIKit/UIKit.h>

// Use the same main-executable exports as GpuWatch.cs. Standalone previews can omit gpu_watch.mm.
static bool STS2GpuFaulted() {
	using Probe = int (*)(void);
	static const auto stopped = reinterpret_cast<Probe>(dlsym(RTLD_MAIN_ONLY, "sts2_gpu_picture_stopped"));
	if (stopped) return stopped() != 0;
	// Older hosts only count errors. This includes expected background rejections,
	// so never let that count supersede a working presentation monitor.
	static const auto errors = reinterpret_cast<Probe>(dlsym(RTLD_MAIN_ONLY, "sts2_gpu_errors"));
	return errors && errors() > 0;
}

static UIColor *STS2Color(unsigned rgb) {
	return [UIColor colorWithRed:((rgb >> 16) & 255) / 255.0
						   green:((rgb >> 8) & 255) / 255.0
							blue:(rgb & 255) / 255.0 alpha:1];
}

static UILabel *STS2Label(UIFont *font, UIColor *color) {
	UILabel *label = [[UILabel alloc] init];
	label.font = [[UIFontMetrics defaultMetrics] scaledFontForFont:font];
	label.adjustsFontForContentSizeCategory = YES;
	label.textColor = color;
	label.numberOfLines = 0;
	return label;
}

@interface STS2SetupOverlay : UIView
@property(strong, nonatomic) UIView *card;
@property(strong, nonatomic) UIScrollView *scroll;
@property(strong, nonatomic) UILabel *brand;
@property(strong, nonatomic) UILabel *title;
@property(strong, nonatomic) UILabel *status;
@property(strong, nonatomic) UILabel *percent;
@property(strong, nonatomic) UIProgressView *bar;
@property(strong, nonatomic) UIButton *button;
@property(strong, nonatomic) NSTimer *gpuPoll;
@property(nonatomic) BOOL gpuFault;
- (void)preferInline:(BOOL)useInline;
- (void)showTitle:(NSString *)title status:(NSString *)status fraction:(float)fraction button:(NSString *)label;
@end

@implementation STS2SetupOverlay

- (instancetype)initWithFrame:(CGRect)frame {
	self = [super initWithFrame:frame];
	if (!self) return nil;
	self.autoresizingMask = UIViewAutoresizingFlexibleWidth | UIViewAutoresizingFlexibleHeight;
	self.overrideUserInterfaceStyle = UIUserInterfaceStyleDark;
	self.accessibilityViewIsModal = YES;
	// SteaMuxHall's canvas, card, text and primary action colours.
	self.backgroundColor = STS2Color(0x05080e);
	UIColor *primary = STS2Color(0xf8fafc);
	UIColor *secondary = STS2Color(0x94a3b8);
	UIColor *emerald = STS2Color(0x2ecc8f);

	_card = [[UIView alloc] init];
	_card.backgroundColor = STS2Color(0x0d141e);
	_card.layer.cornerRadius = 22;
	_card.layer.cornerCurve = kCACornerCurveContinuous;
	_card.layer.borderColor = STS2Color(0x1a2738).CGColor;
	_card.layer.borderWidth = 1;
	[self addSubview:_card];

	_scroll = [[UIScrollView alloc] init];
	_scroll.indicatorStyle = UIScrollViewIndicatorStyleWhite;
	_scroll.contentInsetAdjustmentBehavior = UIScrollViewContentInsetAdjustmentNever;
	[_card addSubview:_scroll];

	_brand = STS2Label([UIFont systemFontOfSize:15 weight:UIFontWeightBold], emerald);
	_brand.text = @"SteaMux";
	[_scroll addSubview:_brand];
	_percent = STS2Label([UIFont monospacedDigitSystemFontOfSize:15 weight:UIFontWeightSemibold], primary);
	_percent.textAlignment = NSTextAlignmentRight;
	_percent.isAccessibilityElement = NO; // The bar announces the same value.
	[_scroll addSubview:_percent];
	_title = STS2Label([UIFont systemFontOfSize:21 weight:UIFontWeightBold], primary);
	_title.accessibilityTraits |= UIAccessibilityTraitHeader;
	[_scroll addSubview:_title];

	_bar = [[UIProgressView alloc] initWithProgressViewStyle:UIProgressViewStyleDefault];
	_bar.progressTintColor = emerald;
	_bar.trackTintColor = STS2Color(0x13382c);
	_bar.layer.cornerRadius = 3;
	_bar.clipsToBounds = YES;
	_bar.accessibilityLabel = @"总进度";
	_bar.hidden = YES;
	[_scroll addSubview:_bar];
	_status = STS2Label([UIFont systemFontOfSize:15 weight:UIFontWeightRegular], secondary);
	[_scroll addSubview:_status];

	// Keep the explicit action reachable even when a diagnostic spans several screens.
	_button = [UIButton buttonWithType:UIButtonTypeSystem];
	_button.backgroundColor = emerald;
	_button.titleLabel.font = [[UIFontMetrics defaultMetrics] scaledFontForFont:
			[UIFont systemFontOfSize:17 weight:UIFontWeightSemibold] maximumPointSize:26];
	_button.titleLabel.adjustsFontForContentSizeCategory = YES;
	_button.titleLabel.adjustsFontSizeToFitWidth = YES;
	_button.titleLabel.minimumScaleFactor = 0.65;
	[_button setTitleColor:STS2Color(0x04140d) forState:UIControlStateNormal];
	[_button addTarget:self action:@selector(close) forControlEvents:UIControlEventTouchUpInside];
	_button.hidden = YES;
	_button.enabled = NO;
	[_card addSubview:_button];
	return self;
}

// The transparent shield blocks taps on controls underneath during non-cancellable work.
// Keep the latest native labels and bar ready in case Metal stops presenting mid-batch.
- (void)preferInline:(BOOL)useInline {
	if (useInline && !_gpuFault) _gpuFault = STS2GpuFaulted();
	BOOL shield = useInline && !_gpuFault;
	if (shield == _card.hidden) return;
	_card.hidden = shield;
	self.opaque = !shield;
	self.backgroundColor = shield ? UIColor.clearColor : STS2Color(0x05080e);
	self.isAccessibilityElement = shield;
	if (shield) {
		self.accessibilityTraits = UIAccessibilityTraitUpdatesFrequently;
		// Check even if no progress callback arrives during a long batch.
		_gpuPoll = [NSTimer scheduledTimerWithTimeInterval:0.5 target:self selector:@selector(pollGPU:)
												 userInfo:nil repeats:YES];
		_gpuPoll.tolerance = 0.1;
	} else {
		[_gpuPoll invalidate];
		_gpuPoll = nil;
		self.accessibilityLabel = nil;
		self.accessibilityValue = nil;
	}
}

- (void)pollGPU:(NSTimer *)timer {
	if (_gpuPoll != timer) return;
	[self preferInline:YES];
	if (!_card.hidden) UIAccessibilityPostNotification(UIAccessibilityScreenChangedNotification, _title);
}

- (void)layoutSubviews {
	[super layoutSubviews];
	CGRect safe = UIEdgeInsetsInsetRect(self.bounds, self.safeAreaInsets);
	if (safe.size.width <= 0 || safe.size.height <= 0) return;
	CGFloat width = MIN(456, safe.size.width - 32);
	CGFloat padding = width < 320 || safe.size.height < 360 ? 16 : 22;
	CGFloat inner = MAX(1, width - 2 * padding);
	CGSize limit = CGSizeMake(inner, CGFLOAT_MAX);
	CGSize brand = [_brand sizeThatFits:limit];
	CGSize percent = _percent.hidden ? CGSizeZero : [_percent sizeThatFits:limit];
	BOOL wrap = !_percent.hidden && brand.width + percent.width + 12 > inner;
	_brand.frame = CGRectMake(0, 0, wrap ? inner : ceil(brand.width), ceil(brand.height));
	_percent.frame = CGRectMake(0, wrap ? CGRectGetMaxY(_brand.frame) + 4 : 0, inner, ceil(percent.height));
	_percent.textAlignment = wrap ? NSTextAlignmentLeft : NSTextAlignmentRight;
	CGFloat y = MAX(CGRectGetMaxY(_brand.frame), CGRectGetMaxY(_percent.frame)) + 14;
	_title.frame = CGRectMake(0, y, inner, ceil([_title sizeThatFits:limit].height));
	y = CGRectGetMaxY(_title.frame);
	if (!_bar.hidden) {
		_bar.frame = CGRectMake(0, y + 16, inner, 6);
		y = CGRectGetMaxY(_bar.frame);
	}
	if (!_status.hidden) {
		_status.frame = CGRectMake(0, y + 12, inner, ceil([_status sizeThatFits:limit].height));
		y = CGRectGetMaxY(_status.frame);
	}
	CGFloat buttonHeight = MAX(48, ceil(_button.titleLabel.font.lineHeight) + 16);
	CGFloat dock = _button.hidden ? 0 : buttonHeight + 18;
	CGFloat height = MIN(y + 2 * padding + dock, safe.size.height - 24);
	_card.frame = CGRectMake(floor(CGRectGetMidX(safe) - width / 2), floor(CGRectGetMidY(safe) - height / 2), width, height);
	_scroll.frame = CGRectMake(padding, padding, inner, MAX(1, height - 2 * padding - dock));
	_scroll.contentSize = CGSizeMake(inner, y);
	_button.frame = CGRectMake(padding, height - padding - buttonHeight, inner, buttonHeight);
	_button.layer.cornerRadius = buttonHeight / 2;
}

- (void)showTitle:(NSString *)title status:(NSString *)status fraction:(float)fraction button:(NSString *)label {
	BOOL changed = ![_title.text isEqualToString:title] || _button.hidden != (label.length == 0);
	_title.text = title;
	_status.text = status;
	_status.hidden = status.length == 0;
	BOOL progress = isfinite(fraction) && fraction >= 0;
	if (progress) {
		float value = MIN(1.0f, fraction);
		// A new stage starts at the supplied total. Never round an unfinished install up to 100%.
		int tenths = MIN(999, (int)roundf(value * 1000));
		_percent.text = value >= 1 ? @"100%" : [NSString stringWithFormat:@"%d.%d%%", tenths / 10, tenths % 10];
		_bar.accessibilityValue = _percent.text;
		BOOL animate = !_card.hidden && !_bar.hidden && !UIAccessibilityIsReduceMotionEnabled() && value > _bar.progress && value < 1;
		[_bar setProgress:value animated:animate];
	}
	_percent.hidden = _bar.hidden = !progress;
	_button.hidden = label.length == 0;
	_button.enabled = !_button.hidden;
	[_button setTitle:label forState:UIControlStateNormal];
	if (changed) _scroll.contentOffset = CGPointZero;
	[self setNeedsLayout];
	if (_card.hidden) {
		self.accessibilityLabel = status.length ? [NSString stringWithFormat:@"%@，%@", title, status] : title;
		self.accessibilityValue = _percent.text;
	}
	if (changed) UIAccessibilityPostNotification(UIAccessibilityScreenChangedNotification, _card.hidden ? (UIView *)self : _title);
}

- (void)close {
	if (_button.hidden || !_button.enabled) return;
	// Only a deliberate tap (or the explicit automated test tap) reaches here.
	// exit(0) would race engine destructors against threads still running.
	fflush(NULL);
	_exit(0);
}
@end

static STS2SetupOverlay *gOverlay = nil;

static UIWindow *STS2KeyWindow(void) {
	for (UIScene *scene in UIApplication.sharedApplication.connectedScenes) {
		if (![scene isKindOfClass:UIWindowScene.class]) continue;
		for (UIWindow *window in ((UIWindowScene *)scene).windows) {
			if (window.isKeyWindow) return window;
		}
	}
	return nil;
}

static NSString *STS2Text(const char *text) {
	return text ? ([NSString stringWithUTF8String:text] ?: @"") : @"";
}

// appearance.mm calls this when the system theme changes. The hall uses a fixed dark palette.
extern "C" void sts2_overlay_set_appearance(int mode) {
	(void)mode;
	gOverlay.overrideUserInterfaceStyle = UIUserInterfaceStyleDark;
}

// Main-thread ABI used by SetupOverlay.cs and gpu_watch.mm. The old step rail is superseded by the total.
extern "C" __attribute__((visibility("default"))) void sts2_overlay_show(const char *steps, const char *title, const char *status, float fraction, const char *button) {
	if (!gOverlay) {
		UIWindow *window = STS2KeyWindow();
		if (!window) return;
		gOverlay = [[STS2SetupOverlay alloc] initWithFrame:window.bounds];
		[window addSubview:gOverlay];
	}

	NSString *heading = STS2Text(title), *detail = STS2Text(status), *action = STS2Text(button);
	// gpu_watch.mm can also show this card directly without going through the managed launcher.
	const char *preview = getenv("STS2_SCREEN");
	if (!(preview && *preview) && [heading isEqualToString:@"The picture stopped"]) {
		heading = @"游戏画面已停止刷新";
		detail = @"请关闭并重新打开 SteaMux，游戏将从最近一次保存的位置继续。";
		action = @"关闭应用";
	}
	BOOL useInline = steps && strcmp(steps, "steamux:inline") == 0 && action.length == 0 && isfinite(fraction) && fraction >= 0;
	[gOverlay preferInline:useInline];
	[gOverlay showTitle:heading status:detail fraction:fraction button:action];
}

extern "C" __attribute__((visibility("default"))) void sts2_overlay_press(void) {
	const char *autoTap = getenv("STS2_AUTO_TAP");
	if (autoTap && *autoTap) [gOverlay close];
}

// gpu_watch.mm leaves warmup alone while this screen is up, even if the engine stops presenting.
extern "C" __attribute__((visibility("default"))) int sts2_overlay_shown(void) {
	return gOverlay != nil;
}

__attribute__((used)) static void *volatile gOverlayExports[] = {
	(void *)&sts2_overlay_show, (void *)&sts2_overlay_press, (void *)&sts2_overlay_shown
};
