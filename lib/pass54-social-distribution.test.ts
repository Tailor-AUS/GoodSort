import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { detectInAppBrowser, buildAndroidChromeIntentUrl } from "./in-app-browser.ts";
import { buildStoryReferralUrl } from "./story-card.ts";
import { TRACKED_EVENTS } from "./analytics.ts";

const ROOT = new URL("..", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");

function read(rel: string): string {
  return fs.readFileSync(path.join(ROOT, rel), "utf8");
}

describe("Pass 54 — Social & Instagram distribution kit", () => {
  it("detects Instagram, Facebook, TikTok, LinkedIn, Snapchat in-app browsers accurately", () => {
    assert.deepEqual(
      detectInAppBrowser("Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) Instagram 350.0.0.28.103"),
      { isInApp: true, appName: "Instagram", isIos: true, isAndroid: false },
    );
    assert.deepEqual(
      detectInAppBrowser("Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 [FBAN/FBIOS;FBAV/480.0]"),
      { isInApp: true, appName: "Facebook", isIos: false, isAndroid: true },
    );
    assert.equal(
      detectInAppBrowser("Mozilla/5.0 (Linux; Android 13) BytedanceWebview/d8a21c6 TikTok").appName,
      "TikTok",
    );
    assert.equal(
      detectInAppBrowser("Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) Safari/604.1").isInApp,
      false,
    );
    assert.equal(
      detectInAppBrowser("Mozilla/5.0 (Linux; Android 14) Chrome/131.0.0.0 Mobile Safari/537.36").isInApp,
      false,
    );
  });

  it("builds safe Android Chrome intent URLs only for https:// links", () => {
    assert.equal(
      buildAndroidChromeIntentUrl("https://thegoodsort.org/scan?utm_source=instagram"),
      "intent://thegoodsort.org/scan?utm_source=instagram#Intent;scheme=https;package=com.android.chrome;end",
    );
    assert.equal(buildAndroidChromeIntentUrl("http://thegoodsort.org/scan"), null);
    assert.equal(buildAndroidChromeIntentUrl("javascript:alert(1)"), null);
    assert.equal(buildAndroidChromeIntentUrl("not-a-url"), null);
  });

  it("buildStoryReferralUrl preserves referrer params and defaults utm_source=ig-story", () => {
    const withRef = buildStoryReferralUrl("https://thegoodsort.org/brisbane/moorooka?r=abc-123");
    assert.match(withRef, /r=abc-123/);
    assert.match(withRef, /utm_source=ig-story/);

    const withSrc = buildStoryReferralUrl("https://thegoodsort.org/go?src=st-lizzies");
    assert.match(withSrc, /src=st-lizzies/);
    assert.doesNotMatch(withSrc, /utm_source=/);

    const withBad = buildStoryReferralUrl("javascript:alert(1)");
    assert.equal(withBad, "https://thegoodsort.org/go?utm_source=ig-story");
  });

  it("ships /go bio hub, route OG PNGs/metadata, lockstep analytics allowlists, and AU PROD_API_URL", () => {
    assert.ok(fs.existsSync(path.join(ROOT, "app/go/page.tsx")));
    assert.ok(fs.existsSync(path.join(ROOT, "app/go/layout.tsx")));
    assert.ok(fs.existsSync(path.join(ROOT, "app/(runner)/runner/signup/layout.tsx")));
    assert.ok(fs.existsSync(path.join(ROOT, "app/bags/layout.tsx")));

    for (const imgRel of ["public/images/og-runner-brisbane.png", "public/images/og-go-hub.png"]) {
      const buf = fs.readFileSync(path.join(ROOT, imgRel));
      assert.ok(buf.length > 5000, `${imgRel} should be a non-empty PNG`);
      assert.deepEqual([...buf.subarray(0, 4)], [0x89, 0x50, 0x4e, 0x47], `${imgRel} must be valid PNG`);
    }

    assert.ok((TRACKED_EVENTS as readonly string[]).includes("in_app_browser_detected"));
    assert.ok((TRACKED_EVENTS as readonly string[]).includes("story_card_generated"));

    const programCs = read("src/GoodSort.Api/Program.cs");
    assert.match(programCs, /"in_app_browser_detected"/);
    assert.match(programCs, /"story_card_generated"/);
    assert.match(programCs, /campaignSources/);

    const configTs = read("lib/config.ts");
    assert.match(configTs, /https:\/\/api\.thegoodsort\.org/);
    assert.doesNotMatch(configTs, /livelyfield-64227152/);

    const scanPage = read("app/scan/page.tsx");
    const loginPage = read("app/(auth)/login/page.tsx");
    assert.match(scanPage, /InAppBrowserBanner/);
    assert.match(loginPage, /InAppBrowserBanner/);

    const sitemap = read("app/sitemap.ts");
    assert.match(sitemap, /absoluteUrl\("\/go"\)/);

    const authGuard = read("app/components/shared/auth-guard.tsx");
    assert.match(authGuard, /"\/go"/);

    const iabBanner = read("app/components/shared/in-app-browser-banner.tsx");
    assert.match(iabBanner, /\$\{DISMISS_KEY\}_\$\{mode\}/);

    const storyCard = read("lib/story-card.ts");
    assert.match(storyCard, /cans scanned · 10¢ each/);

    const waitlistOg = read("app/og/waitlist-og.tsx");
    assert.doesNotMatch(waitlistOg, /driver trip|Volume run/i);

    const layout = read("app/layout.tsx");
    const sw = read("public/sw.js");
    assert.match(layout, /name="app-version"\s+content="20261112-qa-pass55"/);
    assert.match(sw, /const SW_VERSION = "20261112-qa-pass55";/);
  });
});
