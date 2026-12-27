import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import {
  isNativeCapacitorApp,
  isNativeIosApp,
  resolveUniversalLinkPath,
  triggerNativeHaptic,
} from "./native-ios.ts";

const ROOT = new URL("..", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");

function read(rel: string): string {
  return fs.readFileSync(path.join(ROOT, rel), "utf8");
}

describe("Pass 46 — Apple iOS Capacitor scaffold, App Store privacy/entitlements & COEX guide copy parity", () => {
  it("configures Capacitor iOS for org.thegoodsort.app using static Next.js export (out/) and Liquid Glass sky backdrop", () => {
    const capCfg = read("capacitor.config.ts");
    assert.match(capCfg, /appId:\s*"org\.thegoodsort\.app"/);
    assert.match(capCfg, /appName:\s*"The Good Sort"/);
    assert.match(capCfg, /webDir:\s*"out"/);
    assert.match(capCfg, /iosScheme:\s*"capacitor"/);
    assert.match(capCfg, /backgroundColor:\s*"#226b91"/);

    const pkg = JSON.parse(read("package.json")) as { scripts: Record<string, string>; dependencies: Record<string, string> };
    assert.ok(pkg.scripts["ios:build"], "ios:build script required");
    assert.ok(pkg.scripts["ios:sync"], "ios:sync script required");
    assert.ok(pkg.scripts["ios:open"], "ios:open script required");
    assert.ok(pkg.dependencies["@capacitor/core"], "@capacitor/core dependency required");
    assert.ok(pkg.dependencies["@capacitor/app"], "@capacitor/app dependency required for Universal Links");
    assert.ok(pkg.dependencies["@capacitor/status-bar"], "@capacitor/status-bar dependency required");
    assert.ok(pkg.dependencies["@capacitor/haptics"], "@capacitor/haptics dependency required");

    const cfgSrc = read("lib/config.ts");
    assert.match(cfgSrc, /protocol === "capacitor:" \|\| protocol === "ionic:"/);
  });

  it("overrides Capacitor's default iOS Router so extensionless Next.js static HTML routes resolve instead of falling back to index.html", () => {
    const viewSwift = read("ios/App/App/CapacitorView.swift");
    assert.match(viewSwift, /struct GoodSortStaticHtmlRouter:\s*Router/);
    assert.match(viewSwift, /htmlCandidate = normalizedBase \+ relativePath \+ "\.html"/);
    assert.match(viewSwift, /dirIndexCandidate = normalizedBase \+ relativePath \+ "\/index\.html"/);
    assert.match(viewSwift, /class GoodSortBridgeViewController:\s*CAPBridgeViewController/);
    assert.match(viewSwift, /override public func router\(\) -> Router/);
    assert.match(viewSwift, /GoodSortBridgeViewController\(\)/);

    const iosCapCfg = JSON.parse(read("ios/App/App/capacitor.config.json")) as { packageClassList: string[] };
    assert.ok(iosCapCfg.packageClassList.includes("AppPlugin"), "AppPlugin must be listed in packageClassList");
    assert.ok(iosCapCfg.packageClassList.includes("HapticsPlugin"));
    assert.ok(iosCapCfg.packageClassList.includes("StatusBarPlugin"));
  });

  it("declares Apple App Store Info.plist usage strings, export-compliance flag, arm64, PrivacyInfo.xcprivacy, and Universal Links entitlements wired in Xcode", () => {
    const plist = read("ios/App/App/Info.plist");
    assert.match(plist, /<key>NSCameraUsageDescription<\/key>/);
    assert.match(plist, /<key>NSPhotoLibraryUsageDescription<\/key>/);
    assert.match(plist, /<key>NSLocationWhenInUseUsageDescription<\/key>/);
    assert.match(plist, /<key>ITSAppUsesNonExemptEncryption<\/key>\s*<false\/>/);
    assert.match(plist, /<string>arm64<\/string>/);
    assert.doesNotMatch(plist, /<string>armv7<\/string>/);

    const privacy = read("ios/App/App/PrivacyInfo.xcprivacy");
    assert.match(privacy, /<key>NSPrivacyTracking<\/key>\s*<false\/>/);
    assert.match(privacy, /NSPrivacyAccessedAPICategoryUserDefaults/);
    assert.match(privacy, /<string>CA92\.1<\/string>/);

    const entitlements = read("ios/App/App/App.entitlements");
    assert.match(entitlements, /com\.apple\.developer\.associated-domains/);
    assert.match(entitlements, /applinks:thegoodsort\.org/);
    assert.match(entitlements, /webcredentials:thegoodsort\.org/);

    const pbxproj = read("ios/App/App.xcodeproj/project.pbxproj");
    assert.match(pbxproj, /PRODUCT_BUNDLE_IDENTIFIER = org\.thegoodsort\.app;/);
    assert.match(pbxproj, /PrivacyInfo\.xcprivacy in Resources/);
    const entitlementMatches = pbxproj.match(/CODE_SIGN_ENTITLEMENTS = App\/App\.entitlements;/g) ?? [];
    assert.equal(entitlementMatches.length, 2, "CODE_SIGN_ENTITLEMENTS must be set for both Debug and Release configs");
  });

  it("ships a genuine opaque 1024x1024 RGB PNG App Store icon with zero alpha channel", () => {
    const iconBuf = fs.readFileSync(path.join(ROOT, "ios/App/App/Assets.xcassets/AppIcon.appiconset/AppIcon-512@2x.png"));
    // PNG signature (8 bytes) + IHDR chunk (width @16..19, height @20..23, colorType @25 where 2 = RGB opaque)
    assert.equal(iconBuf.subarray(0, 8).toString("hex"), "89504e470d0a1a0a");
    assert.equal(iconBuf.readUInt32BE(16), 1024, "App Store icon width must be 1024px");
    assert.equal(iconBuf.readUInt32BE(20), 1024, "App Store icon height must be 1024px");
    assert.equal(iconBuf[25], 2, "App Store icon PNG colorType must be 2 (RGB without alpha channel)");
  });

  it("serves valid Universal Links AASA JSON under /.well-known/apple-app-site-association", () => {
    const aasa = JSON.parse(read("public/.well-known/apple-app-site-association")) as {
      applinks: { details: Array<{ appIDs: string[]; components: Array<{ "/": string }> }> };
      webcredentials: { apps: string[] };
    };
    assert.ok(aasa.applinks.details[0].appIDs[0].endsWith(".org.thegoodsort.app"));
    assert.ok(aasa.applinks.details[0].components.some((c) => c["/"] === "/scan*"));
    assert.ok(aasa.webcredentials.apps[0].endsWith(".org.thegoodsort.app"));

    const swa = JSON.parse(read("public/staticwebapp.config.json")) as {
      routes: Array<{ route: string; headers?: Record<string, string> }>;
    };
    const aasaRoute = swa.routes.find((r) => r.route === "/.well-known/apple-app-site-association");
    assert.equal(aasaRoute?.headers?.["Content-Type"], "application/json");
  });

  it("validates Universal Links strictly to thegoodsort.org and wires appUrlOpen + getLaunchUrl + InstallPrompt native suppression", () => {
    assert.equal(resolveUniversalLinkPath("https://thegoodsort.org/scan?src=flyer-moorooka"), "/scan?src=flyer-moorooka");
    assert.equal(
      resolveUniversalLinkPath("https://www.thegoodsort.org/invite?r=12345678-1234-1234-1234-1234567890ab#top"),
      "/invite?r=12345678-1234-1234-1234-1234567890ab#top",
    );
    assert.equal(resolveUniversalLinkPath("https://thegoodsort.org"), "/");
    assert.equal(resolveUniversalLinkPath("http://thegoodsort.org/scan"), null);
    assert.equal(resolveUniversalLinkPath("https://evil.example/scan"), null);
    assert.equal(resolveUniversalLinkPath("https://thegoodsort.org//evil.example"), null);
    assert.equal(resolveUniversalLinkPath("https://thegoodsort.org:8443/scan"), null);
    assert.equal(resolveUniversalLinkPath("https://user@thegoodsort.org/scan"), null);
    assert.equal(resolveUniversalLinkPath("https://thegoodsort.org/%2e%2e/secret"), null);
    assert.equal(resolveUniversalLinkPath("javascript:alert(1)"), null);

    const bridge = read("app/components/shared/native-ios-bridge.tsx");
    assert.match(bridge, /subscribeNativeUniversalLinks/);
    assert.match(bridge, /router\.push\(internalPath\)/);

    const installPrompt = read("app/components/shared/install-prompt.tsx");
    assert.match(installPrompt, /isNativeCapacitorApp\(\)/);
  });

  it("safely no-ops native iOS helpers on SSR / web and aligns Brisbane guide copy with Moorooka/Annerley/Tarragindi wedge", async () => {
    assert.equal(isNativeIosApp(), false);
    assert.equal(isNativeCapacitorApp(), false);
    await assert.doesNotReject(() => triggerNativeHaptic("light", 10));

    const guide = read("app/guides/containers-for-change-brisbane/page.tsx");
    assert.match(guide, /Moorooka, Annerley, and Tarragindi \(4103\/4105\/4121\)/);
    assert.match(guide, /Yeerongpilly, Fairfield, and Salisbury refund points/);
  });
});
