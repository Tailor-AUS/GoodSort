import { afterEach, describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { classifyMaterialFromOFF, lookupLocal } from "./containers.ts";
import { searchPhoton } from "./photon.ts";

const ROOT = new URL("..", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");

function read(rel: string): string {
  return fs.readFileSync(path.join(ROOT, rel), "utf8");
}

describe("Pass 44 — GoodSort#1 QLD wine/spirit eligibility, Photon dedup/ranking & mobile/desktop conversion fixes", () => {
  const originalFetch = globalThis.fetch;

  afterEach(() => {
    globalThis.fetch = originalFetch;
  });

  it("matches AU Coca-Cola 375ml barcode 9300675001113 locally and classifies wine/spirit categories as glass", () => {
    const coke = lookupLocal("9300675001113");
    assert.ok(coke, "9300675001113 must resolve locally");
    assert.equal(coke.material, "aluminium");
    assert.equal(coke.refund_cents, 8);

    assert.equal(classifyMaterialFromOFF({ categories: "Australian Shiraz, Red Wines" }), "glass");
    assert.equal(classifyMaterialFromOFF({ categories: "Bourbon Whiskey" }), "glass");
    assert.equal(classifyMaterialFromOFF({ categories: "Champagne & Prosecco" }), "glass");
    assert.equal(classifyMaterialFromOFF({ categories: "Agave Tequila" }), "glass");
  });

  it("deduplicates identical Photon dropdown rows and ranks singularized street stems above unrelated streets", async () => {
    globalThis.fetch = (async () =>
      new Response(
        JSON.stringify({
          features: [
            {
              type: "Feature",
              geometry: { type: "Point", coordinates: [153.0401, -27.5231] },
              properties: { street: "Toohey Road", district: "Tarragindi", city: "Brisbane", state: "Queensland", postcode: "4121", countrycode: "AU" },
            },
            {
              type: "Feature",
              geometry: { type: "Point", coordinates: [153.0405, -27.5235] },
              properties: { street: "Toohey Road", district: "Tarragindi", city: "Brisbane", state: "Queensland", postcode: "4121", countrycode: "AU" },
            },
            {
              type: "Feature",
              geometry: { type: "Point", coordinates: [153.0451, -27.5261] },
              properties: { street: "Weller Road", district: "Tarragindi", city: "Brisbane", state: "Queensland", postcode: "4121", countrycode: "AU" },
            },
            {
              type: "Feature",
              geometry: { type: "Point", coordinates: [153.0459, -27.5269] },
              properties: { street: "Weller Road", district: "Tarragindi", city: "Brisbane", state: "Queensland", postcode: "4121", countrycode: "AU" },
            },
          ],
        }),
        { status: 200, headers: { "Content-Type": "application/json" } },
      )) as typeof fetch;

    const results = await searchPhoton("10 Wellers Rd, Tarragindi");
    assert.equal(results.length, 2, "Duplicate formatted road segments must collapse to one entry per street");
    assert.equal(results[0].properties.street, "Weller Road", "Singularized 'Wellers' must rank Weller Road above Toohey Road");
  });

  it("fixes hero How it works anchor, unified 4-bag guide copy, strata FAQ, and Tarragindi suburb chip", () => {
    const home = read("app/components/marketing/marketing-home.tsx");
    assert.match(home, /href="#how-it-works"[^>]*>How it works/);
    assert.doesNotMatch(home, /href="\/terms"[^>]*>How it works/);
    assert.match(home, /aria-label="Mobile navigation"/);
    assert.match(home, /wine &amp; spirit glass bottles/i);

    const finder = read("app/components/marketing/suburb-finder.tsx");
    assert.match(finder, /"moorooka",\s*"annerley",\s*"tarragindi"/);

    const guide = read("app/guides/containers-for-change-brisbane/page.tsx");
    assert.match(guide, /Aluminium cans \(ALU\)/);
    assert.match(guide, /Clear plastic bottles \(CLR\)/);
    assert.match(guide, /Coloured plastic &amp; poppers \(COL\)/);
    assert.match(guide, /Glass bottles \(GLS\)/);
    assert.match(guide, /body-corporate/i);
    assert.match(guide, /href="\/privacy"/);

    const brisbaneIndex = read("app/brisbane/page.tsx");
    assert.match(brisbaneIndex, /<SuburbFinder\s*\/>/);
  });

  it("fixes /scan signed-out barcode preview, desktop fallback card, and non-generic refusal banner", () => {
    const scan = read("app/scan/page.tsx");
    assert.match(scan, /pendingBarcodePreview/);
    assert.match(scan, /Back to scanner/);
    assert.match(scan, /9300675001113/);
    assert.match(scan, /isServerRefusal/);
    assert.match(scan, /wine &amp; spirit glass bottles/i);
    assert.match(scan, /Not eligible under QLD Containers for Change/);
  });

  it("fixes /onboard progressive payout, unit CTA, AddressAutocomplete white input, PostScanSetup 16px inputs, /flyer wrapping, /invite signed-out preview, and /runner/signup bike/walk UX", () => {
    const onboard = read("app/(auth)/onboard/page.tsx");
    assert.match(onboard, /showPayoutSection/);
    assert.match(onboard, /Join building waitlist/);
    assert.match(onboard, /Add PayID or bank details now/);

    const ac = read("app/components/shared/address-autocomplete.tsx");
    assert.match(ac, /bg-white\/95/);

    const postScan = read("app/components/shared/post-scan-setup.tsx");
    assert.doesNotMatch(postScan, /text-\[15px\] text-slate-900/);
    assert.match(postScan, /const wantPayout = editingPayout && \(hasEnteredPayout \|\| !wantAddress\);/);

    const flyer = read("app/flyer/page.tsx");
    assert.match(flyer, /break-all sm:break-words/);
    assert.match(flyer, /Start Your Street Network/);

    const invite = read("app/invite/page.tsx");
    assert.match(invite, /signedOutPreview/);
    assert.match(invite, /Sign in for your personal link/);

    const runnerSignup = read("app/(runner)/runner/signup/page.tsx");
    assert.match(runnerSignup, /vehicleType === "car" \|\| vehicleType === "ute"/);
    assert.match(runnerSignup, /~3¢\/container/);

    const bags = read("app/bags/page.tsx");
    assert.match(bags, /bg-white\/95 hover:bg-white px-3\.5 py-1\.5 text-xs font-extrabold text-slate-950/);
  });
});
