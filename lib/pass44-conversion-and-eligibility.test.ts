import { afterEach, describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { assessQldBarcodeEligibility, classifyMaterialFromOFF, createUnknownContainer, lookupLocal } from "./containers.ts";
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

    // Signed-out / barcode QLD eligibility guard: only verified 150mL-3L eligible drinks credit +8c
    assert.equal(assessQldBarcodeEligibility(coke).status, "eligible");
    assert.equal(assessQldBarcodeEligibility(createUnknownContainer("9999999999999")).status, "unverified");
    assert.equal(
      assessQldBarcodeEligibility({
        barcode: "9300633100010",
        name: "Pauls Full Cream Milk 2L",
        brand: "Pauls",
        size_ml: 2000,
        material: "hdpe",
        weight_g: 40,
        refund_cents: 8,
        source: "openfoodfacts",
        confidence: "high",
        sizeKnown: true,
        categories: "Milks, Dairy",
      }).status,
      "ineligible",
    );
    assert.equal(
      assessQldBarcodeEligibility({
        barcode: "5000281020010",
        name: "Mini Whisky 50ml",
        brand: "Example",
        size_ml: 50,
        material: "glass",
        weight_g: 100,
        refund_cents: 8,
        source: "openfoodfacts",
        confidence: "high",
        sizeKnown: true,
      }).status,
      "ineligible",
    );
    assert.equal(
      assessQldBarcodeEligibility({
        barcode: "9300675999999",
        name: "Mystery Soda",
        brand: "Unknown",
        size_ml: 375,
        material: "aluminium",
        weight_g: 14,
        refund_cents: 8,
        source: "openfoodfacts",
        confidence: "medium",
        sizeKnown: false,
      }).status,
      "unverified",
    );
    // "from concentrate" <1L juice and 1L+ fruit juice drinks stay eligible; 100% pure 1L+ juice stays ineligible
    assert.equal(
      assessQldBarcodeEligibility({
        barcode: "9300633200010",
        name: "Apple Juice from concentrate 250ml",
        brand: "Golden Circle",
        size_ml: 250,
        material: "liquid_paperboard",
        weight_g: 10,
        refund_cents: 8,
        source: "openfoodfacts",
        confidence: "high",
        sizeKnown: true,
      }).status,
      "eligible",
    );
    assert.equal(
      assessQldBarcodeEligibility({
        barcode: "9300633200027",
        name: "Tropical Fruit Juice Drink 2L",
        brand: "Golden Circle",
        size_ml: 2000,
        material: "pet",
        weight_g: 42,
        refund_cents: 8,
        source: "openfoodfacts",
        confidence: "high",
        sizeKnown: true,
      }).status,
      "eligible",
    );
    assert.equal(
      assessQldBarcodeEligibility({
        barcode: "9300633200089",
        name: "Mango Nectar 1L",
        brand: "Golden Circle",
        size_ml: 1000,
        material: "liquid_paperboard",
        weight_g: 30,
        refund_cents: 8,
        source: "openfoodfacts",
        confidence: "high",
        sizeKnown: true,
      }).status,
      "eligible",
    );
    assert.equal(
      assessQldBarcodeEligibility({
        barcode: "9300633200034",
        name: "100% Pure Orange Juice 2L",
        brand: "Daily Juice",
        size_ml: 2000,
        material: "pet",
        weight_g: 42,
        refund_cents: 8,
        source: "openfoodfacts",
        confidence: "high",
        sizeKnown: true,
      }).status,
      "ineligible",
    );
    assert.equal(
      assessQldBarcodeEligibility({
        barcode: "9300633200058",
        name: "Orange Juice 2L",
        brand: "Daily Juice",
        size_ml: 2000,
        material: "pet",
        weight_g: 42,
        refund_cents: 8,
        source: "openfoodfacts",
        confidence: "high",
        sizeKnown: true,
      }).status,
      "ineligible",
    );
    assert.equal(
      assessQldBarcodeEligibility({
        barcode: "9300633200065",
        name: "Freshly Squeezed Orange Juice 2L",
        brand: "Daily Juice",
        size_ml: 2000,
        material: "pet",
        weight_g: 42,
        refund_cents: 8,
        source: "openfoodfacts",
        confidence: "high",
        sizeKnown: true,
      }).status,
      "ineligible",
    );
    assert.equal(
      assessQldBarcodeEligibility({
        barcode: "9300633200072",
        name: "Sparkling Apple Juice 1.25L",
        brand: "Appletiser",
        size_ml: 1250,
        material: "glass",
        weight_g: 300,
        refund_cents: 8,
        source: "openfoodfacts",
        confidence: "high",
        sizeKnown: true,
      }).status,
      "ineligible",
    );
    assert.equal(
      assessQldBarcodeEligibility({
        barcode: "9300633200041",
        name: "Cordial Concentrate 2L",
        brand: "Cottee's",
        size_ml: 2000,
        material: "pet",
        weight_g: 42,
        refund_cents: 8,
        source: "openfoodfacts",
        confidence: "high",
        sizeKnown: true,
      }).status,
      "ineligible",
    );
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

  it("fixes /scan signed-out barcode preview, camera-unavailable fallback, and explicit confirmRefusal", () => {
    const scan = read("app/scan/page.tsx");
    assert.match(scan, /pendingBarcodePreview/);
    assert.match(scan, /assessQldBarcodeEligibility/);
    assert.match(scan, /Excluded in QLD/);
    assert.match(scan, /Check on save/);
    assert.match(scan, /Back to scanner/);
    assert.match(scan, /9300675001113/);
    assert.match(scan, /const \[confirmRefusal, setConfirmRefusal\] = useState\(false\)/);
    assert.match(scan, /const isServerRefusal = apiError && confirmRefusal && Boolean\(aiMessage\)/);
    assert.match(scan, /!cameraReady && cameraUnavailable/);
    assert.match(scan, /Starting camera…/);
    assert.match(scan, /wine &amp; spirit glass bottles/i);
    assert.match(scan, /Not eligible under QLD Containers for Change/);
  });

  it("fixes /onboard progressive payout, unit CTA, AddressAutocomplete white input, PostScanSetup collapsed payout & 16px inputs, /flyer wrapping, /invite next return path, and /runner/signup bike/walk UX", () => {
    const onboard = read("app/(auth)/onboard/page.tsx");
    assert.match(onboard, /showPayoutSection/);
    assert.match(onboard, /Join building waitlist/);
    assert.match(onboard, /Add PayID or bank details now/);

    const ac = read("app/components/shared/address-autocomplete.tsx");
    assert.match(ac, /bg-white\/95/);

    const postScan = read("app/components/shared/post-scan-setup.tsx");
    assert.doesNotMatch(postScan, /text-\[15px\] text-slate-900/);
    assert.match(postScan, /setEditingPayout\(addressComplete \|\| isPublicBinScan\)/);
    assert.match(postScan, /const wantPayout = editingPayout;/);
    assert.match(postScan, /Add PayID or bank details now/);

    const flyer = read("app/flyer/page.tsx");
    assert.match(flyer, /break-all sm:break-words/);
    assert.match(flyer, /Start Your Street Network/);

    const invite = read("app/invite/page.tsx");
    assert.match(invite, /signedOutPreview/);
    assert.match(invite, /Sign in for your personal link/);
    assert.match(invite, /setNeedsAddress\(true\)/);

    const login = read("app/(auth)/login/page.tsx");
    assert.match(login, /\/verify\?next=/);

    const verify = read("app/(auth)/verify/page.tsx");
    assert.match(verify, /loginUrlWithNext/);

    const runnerSignup = read("app/(runner)/runner/signup/page.tsx");
    assert.match(runnerSignup, /vehicleType === "car" \|\| vehicleType === "ute"/);
    assert.match(runnerSignup, /~3¢\/container/);

    const bags = read("app/bags/page.tsx");
    assert.match(bags, /bg-white\/95 hover:bg-white px-3\.5 py-1\.5 text-xs font-extrabold text-slate-950/);
  });
});
