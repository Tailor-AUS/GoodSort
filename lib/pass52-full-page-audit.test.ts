import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";

const ROOT = new URL("..", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");

function read(rel: string): string {
  return fs.readFileSync(path.join(ROOT, rel), "utf8");
}

describe("Pass 52 — full 21-page audit contrast, copy & AU privacy alignment", () => {
  it("darkens 4-stream tinted glass and backdrop scrim for legible white text", () => {
    const css = read("app/globals.css");
    assert.match(css, /\.liquid-glass-blue\s*\{[\s\S]*?rgba\(10,\s*26,\s*36,\s*0\.48\)/);
    assert.match(css, /\.liquid-glass-teal\s*\{[\s\S]*?rgba\(10,\s*26,\s*36,\s*0\.48\)/);
    assert.match(css, /\.liquid-glass-amber\s*\{[\s\S]*?rgba\(10,\s*26,\s*36,\s*0\.48\)/);
    assert.match(css, /\.liquid-glass-green\s*\{[\s\S]*?rgba\(10,\s*26,\s*36,\s*0\.48\)/);
    assert.match(css, /brightness\(0\.96\)/);

    const backdrop = read("app/components/shared/glass-backdrop.tsx");
    assert.match(backdrop, /brightness-\[1\.04\]/);
    assert.match(backdrop, /rgba\(8,22,32,0\.24\)/);
  });

  it("removes stacked Scan CTAs and legacy driver copy on /bags", () => {
    const bags = read("app/bags/page.tsx");
    assert.doesNotMatch(bags, /\+ Scan a container/);
    assert.doesNotMatch(bags, /our driver|the driver/i);
    assert.match(bags, /your local Runner/);
    assert.match(bags, /signedIn && \(data\?\.bags\.length \?\? 0\) > 0/);
    assert.match(bags, /containers to create a tag →/);
    assert.match(bags, /useState<boolean>\(false\)/);
  });

  it("updates /privacy and /terms to truthful Australia East, api.sovrgn.ai, and 3 km on-demand pooling", () => {
    const privacy = read("app/privacy/page.tsx");
    assert.match(privacy, /Last updated: December 2026/);
    assert.match(privacy, /api\.thegoodsort\.org/);
    assert.match(privacy, /api\.sovrgn\.ai/);
    assert.match(privacy, /Australia East/);
    assert.doesNotMatch(privacy, /East Asia|api\.tailor\.au|1,000 scanned containers/i);
    assert.match(privacy, /hello@thegoodsort\.org/);
    assert.match(privacy, /ABN 13 688 827 572/);

    const terms = read("app/terms/page.tsx");
    assert.match(terms, /Last updated: December 2026/);
    assert.match(terms, /3 km/);
    assert.doesNotMatch(terms, /driver trip|volume run|1,000 containers/i);
    assert.match(terms, /hello@thegoodsort\.org/);
    assert.match(terms, /ABN 13 688 827 572/);
  });

  it("removes legacy 1,000-can volume run and driver wording across core app pages", () => {
    for (const rel of [
      "app/sort/components/waitlist-home.tsx",
      "app/components/shared/waitlist-card.tsx",
      "app/components/shared/account-panel.tsx",
      "app/household/page.tsx",
      "app/invite/page.tsx",
      "app/marketplace/page.tsx",
      "app/(auth)/onboard/page.tsx",
      "app/guides/containers-for-change-brisbane/page.tsx",
    ]) {
      assert.doesNotMatch(read(rel), /driver trip|volume run/i, `${rel} still contains legacy volume-run/driver-trip copy`);
    }

    const runnerSignup = read("app/(runner)/runner/signup/page.tsx");
    assert.match(runnerSignup, /Verify your Runner email/);
    assert.match(runnerSignup, /\$20 min run · 2¢–4¢\/can/);
    assert.match(runnerSignup, /estimatedRunnerBountyCents > 0/);

    const runner = read("app/(runner)/runner/page.tsx");
    assert.match(runner, /Runner payouts/);
    assert.doesNotMatch(runner, /driver bounties/i);

    const onboard = read("app/(auth)/onboard/page.tsx");
    assert.match(onboard, /placeholder="Your first name"/);
    assert.doesNotMatch(onboard, /e\.g\. Sarah/);

    const postScan = read("app/components/shared/post-scan-setup.tsx");
    assert.doesNotMatch(postScan, /our driver/i);

    const layout = read("app/layout.tsx");
    const sw = read("public/sw.js");
    assert.match(layout, /name="app-version"\s+content="20261112-qa-pass54"/);
    assert.match(sw, /const SW_VERSION = "20261112-qa-pass54";/);
  });
});
