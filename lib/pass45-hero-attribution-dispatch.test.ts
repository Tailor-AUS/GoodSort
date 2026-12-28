import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { HERO_TRACTION_THRESHOLD, selectHeroSuburbs } from "./brisbane.ts";
import { sanitizeCampaignSource } from "./config.ts";
import { trackCampaignLanding } from "./analytics.ts";
import { buildCourierManifest, computeRunEconomics } from "./dispatch-economics.ts";

const ROOT = new URL("..", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");

function read(rel: string): string {
  return fs.readFileSync(path.join(ROOT, rel), "utf8");
}

describe("Pass 45 — Hero contrast/cold-start polish, PII-free campaign attribution & courier dispatch economics", () => {
  it("keeps Moorooka, Annerley, and Tarragindi pinned during early launch and promotes real traction (>=25 cans or live)", () => {
    const early = selectHeroSuburbs([
      { suburb: "MOOROOKA", households: 1, containers: 2, live: false, needed: 998, bestDay: 3, bestDayName: "Wednesday", byDay: [] },
      { suburb: "BRISBANE CITY", households: 1, containers: 1, live: false, needed: 999, bestDay: 2, bestDayName: "Tuesday", byDay: [] },
    ]);
    assert.deepEqual(
      early.map((s) => ({ slug: s.slug, containers: s.containers })),
      [
        { slug: "moorooka", containers: 2 },
        { slug: "annerley", containers: 0 },
        { slug: "tarragindi", containers: 0 },
      ],
      "1-can test data in Brisbane City must not displace Tarragindi from the hero launch trio",
    );

    const withTraction = selectHeroSuburbs([
      { suburb: "MOOROOKA", households: 3, containers: 40, live: false, needed: 960, bestDay: 3, bestDayName: "Wednesday", byDay: [] },
      { suburb: "COORPAROO", households: 5, containers: HERO_TRACTION_THRESHOLD + 95, live: false, needed: 880, bestDay: 4, bestDayName: "Thursday", byDay: [] },
      { suburb: "TARRAGINDI", households: 2, containers: 5, live: false, needed: 995, bestDay: 1, bestDayName: "Monday", byDay: [] },
    ]);
    assert.equal(withTraction[0].slug, "coorparoo");
    assert.equal(withTraction[1].slug, "moorooka");
    assert.equal(withTraction[2].slug, "annerley");

    const withLive = selectHeroSuburbs([
      { suburb: "YERONGA", households: 12, containers: 1050, live: true, needed: 0, bestDay: 5, bestDayName: "Friday", byDay: [] },
      { suburb: "MOOROOKA", households: 3, containers: 200, live: false, needed: 800, bestDay: 3, bestDayName: "Wednesday", byDay: [] },
    ]);
    assert.equal(withLive[0].slug, "yeronga");
    assert.equal(withLive[0].live, true);
  });

  it("sanitizes campaign source slugs strictly and rejects PII, GUIDs, phones, emails, and traversal", () => {
    assert.equal(sanitizeCampaignSource("st-lizzies"), "st-lizzies");
    assert.equal(sanitizeCampaignSource("  Flyer-Moorooka  "), "flyer-moorooka");
    assert.equal(sanitizeCampaignSource("fb_tarragindi_2026"), "fb_tarragindi_2026");

    assert.equal(sanitizeCampaignSource(""), undefined);
    assert.equal(sanitizeCampaignSource("a"), undefined);
    assert.equal(sanitizeCampaignSource("550e8400-e29b-41d4-a716-446655440000"), undefined);
    assert.equal(sanitizeCampaignSource("550e8400e29b41d4a716446655440000"), undefined);
    assert.equal(sanitizeCampaignSource("0412345678"), undefined);
    assert.equal(sanitizeCampaignSource("9300675001113"), undefined);
    assert.equal(sanitizeCampaignSource("knox@tailor.au"), undefined);
    assert.equal(sanitizeCampaignSource("../admin"), undefined);
    assert.equal(sanitizeCampaignSource("foo?bar=1"), undefined);
    assert.equal(sanitizeCampaignSource("a".repeat(33)), undefined);
  });

  it("deduplicates campaign_landed across A -> B -> A revisits in the same session", () => {
    const prevWindow = (globalThis as Record<string, unknown>).window;
    const prevSession = (globalThis as Record<string, unknown>).sessionStorage;
    const prevFetch = globalThis.fetch;
    const store = new Map<string, string>();
    const sentPaths: string[] = [];
    const mockLocation = { search: "", pathname: "/" };

    try {
      (globalThis as Record<string, unknown>).window = { location: mockLocation };
      (globalThis as Record<string, unknown>).sessionStorage = {
        getItem: (k: string) => store.get(k) ?? null,
        setItem: (k: string, v: string) => store.set(k, v),
        removeItem: (k: string) => store.delete(k),
      };
      globalThis.fetch = (async (_url: unknown, init?: RequestInit) => {
        const body = JSON.parse(String(init?.body ?? "{}")) as { name?: string; path?: string };
        if (body.name === "campaign_landed" && body.path) sentPaths.push(body.path);
        return new Response(null, { status: 202 });
      }) as typeof fetch;

      mockLocation.search = "?src=st-lizzies";
      trackCampaignLanding("Tarragindi");
      mockLocation.search = "?src=fb-moorooka";
      trackCampaignLanding("Moorooka");
      mockLocation.search = "?src=st-lizzies";
      trackCampaignLanding("Tarragindi");

      assert.deepEqual(sentPaths, ["/c/st-lizzies", "/c/fb-moorooka"]);
    } finally {
      if (prevWindow === undefined) delete (globalThis as Record<string, unknown>).window;
      else (globalThis as Record<string, unknown>).window = prevWindow;
      if (prevSession === undefined) delete (globalThis as Record<string, unknown>).sessionStorage;
      else (globalThis as Record<string, unknown>).sessionStorage = prevSession;
      globalThis.fetch = prevFetch;
    }
  });

  it("computes accurate pre-CRP and CRP courier break-even math and formats a complete dispatch manifest", () => {
    const econ = computeRunEconomics({ containers: 1000, courierDollars: 30 });
    assert.equal(econ.estimatedBags, 8);
    assert.equal(econ.preCrpMarginPerCanCents, 2);
    assert.equal(econ.crpMarginPerCanCents, 10.04);
    assert.equal(econ.preCrpNetDollars, -10);
    assert.equal(econ.crpNetDollars, 70.4);
    assert.equal(econ.preCrpBreakEvenContainers, 1500);
    assert.equal(econ.crpBreakEvenContainers, 299);

    const zeroMargin = computeRunEconomics({ containers: 500, courierDollars: 30, sorterCents: 10, coexRefundCents: 10 });
    assert.equal(zeroMargin.preCrpBreakEvenContainers, null);

    const manifest = buildCourierManifest({
      areaName: "Moorooka",
      estimatedContainers: 1000,
      perContainerCents: 3,
      dropPointName: "RECAN Yeerongpilly (Containers for Change)",
      dropPointAddress: "993 Fairfield Rd, Yeerongpilly QLD 4105",
      stopDetails: [
        { sequence: 1, householdName: "Alex's Place", address: "14 Hamilton Rd, Moorooka QLD 4105", estimatedContainers: 250, binIsOut: true },
      ],
    });
    assert.match(manifest, /PICKUP MANIFEST \(Moorooka\)/);
    assert.match(manifest, /~1,000 containers \(~8 bags\)/);
    assert.match(manifest, /1\. Alex's Place — 14 Hamilton Rd, Moorooka QLD 4105.*\[bags on kerb\]/);
    assert.match(manifest, /993 Fairfield Rd, Yeerongpilly QLD 4105/);
  });

  it("wires hero contrast scrim, smooth-scroll #how-it-works, mobile Guide pill, honest Founding cards, QR attribution, live sources, and pickup manifest tools", () => {
    const home = read("app/components/marketing/marketing-home.tsx");
    assert.match(home, /radial-gradient\(ellipse 78% 56% at 50% 44%/);
    assert.match(home, /onClick=\{scrollToHowItWorks\}/);
    assert.match(home, /scroll-mt-16/);
    assert.match(home, /href="\/guides\/containers-for-change-brisbane"[^>]*>\s*Guide/);
    assert.match(home, /Founding streets open · 3 km on-demand/);
    assert.match(home, /selectHeroSuburbs/);
    assert.match(home, /trackCampaignLanding/);

    const flyer = read("app/flyer/page.tsx");
    assert.match(flyer, /qs\.set\("src", `flyer-/);

    const card = read("app/components/marketing/street-card.tsx");
    assert.match(card, /u\.searchParams\.set\("src", `card-\$\{slug\}`\)/);

    const live = read("app/admin/live/page.tsx");
    assert.match(live, /Campaign &amp; Flyer Sources/);
    assert.match(live, /topSources/);

    const pickups = read("app/admin/pickups/page.tsx");
    assert.match(pickups, /Courier \/ Uber Direct Break-Even &amp; Depot Economics/);
    assert.match(pickups, /Copy manifest/);
    assert.match(pickups, /buildCourierManifest/);
  });
});
