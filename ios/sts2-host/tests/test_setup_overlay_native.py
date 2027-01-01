"""Exercise the installation overlay in UIKit via Mac Catalyst, without starting the game."""
from pathlib import Path
import platform
import shutil
import subprocess
import tempfile
import unittest

NATIVE = Path(__file__).resolve().parents[1] / "src/STS2Mobile.FullGame/native"

DRIVER = r"""
#import <UIKit/UIKit.h>
#include <assert.h>
#include <unistd.h>

// Observe explicit taps without terminating the test process.
static int exits = 0;
static void recordExit(int code) { assert(code == 0); exits++; }
#define _exit recordExit
#include "setup_overlay.mm"
#undef _exit

static int gpuErrors = 0, stopped = 0;
extern "C" int sts2_gpu_errors(void) { return gpuErrors; }
#ifndef LEGACY_GPU_PROBE
extern "C" int sts2_gpu_picture_stopped(void) { return stopped; }
#endif

@interface TestOverlay : STS2SetupOverlay
@property(nonatomic) UIEdgeInsets insets;
@end

@implementation TestOverlay
- (UIEdgeInsets)safeAreaInsets { return _insets; }
@end

int main(int argc, char **argv) {
    @autoreleasepool {
        unsetenv("STS2_SCREEN");
        unsetenv("STS2_AUTO_TAP");
        assert(!sts2_overlay_shown());
        TestOverlay *overlay = [[TestOverlay alloc] initWithFrame:CGRectMake(0, 0, 375, 667)];
        gOverlay = overlay;
        overlay.insets = UIEdgeInsetsMake(44, 0, 34, 0);
        sts2_overlay_show("Play=2\tEffects=1", "正在准备游戏特效", "已完成 14 / 158 组", 0.8124f, nullptr);
        [overlay layoutIfNeeded];
        assert(sts2_overlay_shown() && [overlay.brand.text isEqualToString:@"SteaMux"]);
        assert(!overlay.bar.hidden && !overlay.percent.hidden && overlay.button.hidden);
        assert(fabs(overlay.bar.progress - 0.8124) < 0.00001 && [overlay.percent.text isEqualToString:@"81.2%"]);
        assert(CGRectContainsRect(UIEdgeInsetsInsetRect(overlay.bounds, overlay.insets), overlay.card.frame));
        assert(CGRectGetMaxY(overlay.title.frame) < CGRectGetMinY(overlay.bar.frame));
        assert(CGRectGetMaxY(overlay.bar.frame) < CGRectGetMinY(overlay.status.frame));
        sts2_overlay_set_appearance(1);
        assert(overlay.overrideUserInterfaceStyle == UIUserInterfaceStyleDark);

        NSString *test = @(argv[1]);
        if ([test hasPrefix:@"inline"]) {
            sts2_overlay_show("steamux:inline", "正在准备游戏特效", "第 15 / 158 组", 0.82f, nullptr);
            [overlay layoutIfNeeded];
            assert(overlay.card.hidden && !overlay.opaque && overlay.isAccessibilityElement);
            assert([overlay.accessibilityLabel containsString:@"15 / 158"] && [overlay.accessibilityValue isEqualToString:@"82.0%"]);
            assert([overlay hitTest:CGPointMake(40, 50) withEvent:nil] == overlay);
            NSTimer *timer = overlay.gpuPoll;
            assert(timer.valid);
            if ([test isEqualToString:@"inlineBackground"]) {
                gpuErrors++;
                [timer fire];
                assert(overlay.card.hidden && timer.valid && !overlay.gpuFault);
                sts2_overlay_show("steamux:inline", "正在准备游戏特效", "第 16 / 158 组", 0.83f, nullptr);
                assert(overlay.card.hidden && timer.valid && !overlay.gpuFault);
                assert([overlay.accessibilityValue isEqualToString:@"83.0%"]);
                sts2_overlay_show("steamux:inline", "准备完成", "重新打开后生效", 1, "关闭应用");
                assert(!overlay.button.hidden && overlay.button.enabled);
            } else if ([test isEqualToString:@"inlineStoppedTimer"] || [test isEqualToString:@"inlineLegacy"]) {
                if ([test isEqualToString:@"inlineLegacy"]) gpuErrors++;
                else stopped = 1;
                [timer fire];
                gpuErrors = stopped = 0;
                assert(!overlay.card.hidden && [overlay.status.text containsString:@"15 / 158"]);
                sts2_overlay_show("steamux:inline", "继续优化游戏特效", "正在准备", 0.9f, nullptr);
            } else if ([test isEqualToString:@"inlineStopped"]) {
                stopped = 1;
                sts2_overlay_show("steamux:inline", "继续优化游戏特效", "正在准备", 0.9f, nullptr);
            } else if ([test isEqualToString:@"inlineAction"]) {
                sts2_overlay_show("steamux:inline", "准备完成", "重新打开后生效", 1, "关闭应用");
                assert(!overlay.button.hidden);
            } else {
                sts2_overlay_show("steamux:inline-extra", "已离开详情页", "正在准备", 0.9f, nullptr);
            }
            assert(!timer.valid && !overlay.gpuPoll && !overlay.card.hidden && overlay.opaque);
            assert(!overlay.isAccessibilityElement && exits == 0);
        } else if ([test isEqualToString:@"progress"]) {
            sts2_overlay_show("", "正在准备游戏特效", "最后一组", 0.99999f, nullptr);
            assert([overlay.percent.text isEqualToString:@"99.9%"]);
            sts2_overlay_show("", "准备完成", "请重新打开 SteaMux", 1, "关闭应用");
            assert([overlay.percent.text isEqualToString:@"100%"] && overlay.bar.progress == 1);
            assert(!overlay.button.hidden && overlay.button.enabled);
            sts2_overlay_press();
            assert(exits == 0);
            // A CLI driver has no UIApplication dispatch loop. Verify the button wiring and call its target.
            assert([[overlay.button actionsForTarget:overlay forControlEvent:UIControlEventTouchUpInside]
                      containsObject:@"close"]);
            [overlay close];
            assert(exits == 1);
        } else if ([test isEqualToString:@"layout"]) {
            overlay.frame = CGRectMake(0, 0, 667, 320);
            overlay.insets = UIEdgeInsetsMake(0, 44, 21, 44);
            NSString *longText = [@"安装未完成，请重新打开应用后再试。" stringByPaddingToLength:650
                                  withString:@"详细说明" startingAtIndex:0];
            sts2_overlay_show("", "安装未完成", longText.UTF8String, -1, "关闭应用");
            [overlay layoutIfNeeded];
            assert(overlay.bar.hidden && overlay.percent.hidden);
            assert(CGRectContainsRect(UIEdgeInsetsInsetRect(overlay.bounds, overlay.insets), overlay.card.frame));
            assert(overlay.scroll.contentSize.height > overlay.scroll.bounds.size.height);
            assert(CGRectGetMaxY(overlay.scroll.frame) < CGRectGetMinY(overlay.button.frame));
            assert(CGRectContainsRect(overlay.card.bounds, overlay.button.frame));
            assert(overlay.button.bounds.size.height >= 44 && exits == 0);
        } else if ([test isEqualToString:@"gpu"]) {
            sts2_overlay_show("", "The picture stopped", "Game renderer stopped", -1, "Close the app");
            assert([overlay.title.text isEqualToString:@"游戏画面已停止刷新"]);
            assert([overlay.button.currentTitle isEqualToString:@"关闭应用"] && overlay.bar.hidden);
            assert(exits == 0);
        } else if ([test isEqualToString:@"preview"]) {
            setenv("STS2_SCREEN", "reopen", 1);
            setenv("STS2_AUTO_TAP", "Close the app", 1);
            sts2_overlay_press();
            assert(exits == 0);
            sts2_overlay_show("", "Open the app again", "The game is ready.", -1, "Close the app");
            assert([overlay.button.currentTitle isEqualToString:@"Close the app"]);
            assert(exits == 0);
            sts2_overlay_press();
            assert(exits == 1);
        } else return 2;
        puts("PASS");
    }
}
"""


@unittest.skipUnless(shutil.which("xcrun") and platform.machine() == "arm64", "Mac Catalyst on Apple silicon required")
class SetupOverlayTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        tmp = tempfile.TemporaryDirectory()
        cls.addClassCleanup(tmp.cleanup)
        cls.driver = Path(tmp.name) / "driver"
        source = Path(tmp.name) / "driver.mm"
        source.write_text(DRIVER)
        sdk = subprocess.check_output(["xcrun", "--sdk", "macosx", "--show-sdk-path"], text=True).strip()
        compile_args = ["xcrun", "clang++", "-target", "arm64-apple-ios17.0-macabi", "-fobjc-arc", "-std=c++17",
                        "-isysroot", sdk, "-iframework", sdk + "/System/iOSSupport/System/Library/Frameworks",
                        "-I", str(NATIVE), str(source), "-framework", "UIKit", "-framework", "Foundation",
                        "-framework", "QuartzCore", "-framework", "CoreGraphics"]
        cls.legacy_driver = Path(tmp.name) / "legacy-driver"
        subprocess.run([*compile_args, "-o", str(cls.driver)], check=True)
        subprocess.run([*compile_args, "-DLEGACY_GPU_PROBE", "-o", str(cls.legacy_driver)], check=True)

    def run_case(self, case, driver=None):
        result = subprocess.run([str(driver or self.driver), case], check=True, text=True, stdout=subprocess.PIPE, timeout=15)
        self.assertIn("PASS", result.stdout)

    def test_background_errors_alone_do_not_interrupt_inline_progress(self):
        self.run_case("inlineBackground")

    def test_legacy_error_counter_without_stop_probe(self):
        self.run_case("inlineLegacy", self.legacy_driver)

    def test_inline_shield_switches_on_confirmed_stop_and_stays_visible(self):
        self.run_case("inlineStoppedTimer")

    def test_inline_stopped_at_next_sample(self):
        self.run_case("inlineStopped")

    def test_inline_shield_never_hides_an_action(self):
        self.run_case("inlineAction")

    def test_inline_requires_exact_marker(self):
        self.run_case("inlineOther")

    def test_progress_and_explicit_close(self):
        self.run_case("progress")

    def test_landscape_long_message_keeps_button_visible(self):
        self.run_case("layout")

    def test_gpu_stop_screen(self):
        self.run_case("gpu")

    def test_preview_auto_tap_only_when_enabled(self):
        self.run_case("preview")


if __name__ == "__main__":
    unittest.main()
