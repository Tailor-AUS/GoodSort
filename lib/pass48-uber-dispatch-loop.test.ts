import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";

const ROOT = new URL("..", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");

function read(rel: string): string {
  return fs.readFileSync(path.join(ROOT, rel), "utf8");
}

describe("Pass 48 — two-sided Uber dispatch loop & stale copy cleanup", () => {
  it("updates Runner marketplace, sheet, and signup prompts to 3 km on-demand copy", () => {
    const marketplace = read("app/(runner)/runner/components/run-marketplace.tsx");
    const sheet = read("app/(runner)/runner/components/runner-sheet.tsx");
    const runnerPage = read("app/(runner)/runner/page.tsx");

    assert.match(marketplace, /nearby opted-in homes within 3 km cross the \$20 minimum payout/);
    assert.doesNotMatch(marketplace, /1,000 scanned containers across 3\+ homes/i);

    assert.match(sheet, /Waiting for opted-in homes within 3 km to form the next run/);
    assert.doesNotMatch(sheet, /hit 1,000 containers/i);

    assert.match(runnerPage, /claim on-demand 3 km pickup runs/);
    assert.doesNotMatch(runnerPage, /1,000-container suburb runs/i);
    assert.match(runnerPage, /getAvailableRuns\(userLat,\s*userLng,\s*runnerProfile\.serviceRadiusKm\)/);
    assert.match(runnerPage, /!hasRealLocation\)\s*return;/);
    assert.match(runnerPage, /navigator\.geolocation\.watchPosition/);
    assert.match(runnerPage, /navigator\.geolocation\.clearWatch/);
    assert.match(runnerPage, /sendHeartbeat\(coordsRef\.current\.lat,\s*coordsRef\.current\.lng/);
  });

  it("stops fabricating Sunday (day: 0) on bin-day lookup fallback and updates post-scan consent copy", () => {
    const postScan = read("app/components/shared/post-scan-setup.tsx");
    const onboard = read("app/(auth)/onboard/page.tsx");

    assert.match(postScan, /Promise<\{ day: number \| null; area: string \}>/);
    assert.match(postScan, /return \{ day: null, area: councilArea \};/);
    assert.doesNotMatch(postScan, /return \{ day: 0, area: councilArea \};/);
    assert.match(postScan, /Collect my sorted bags from the kerb when I tap Request Pickup — no weekly bin schedule/);

    assert.match(onboard, /Promise<\{ day: number \| null; area: string \| null \}>/);
    assert.match(onboard, /return \{ day: null, area: councilArea \};/);
    assert.doesNotMatch(onboard, /return \{ day: 0, area: councilArea \};/);
    assert.doesNotMatch(onboard, /collectionDay \?\? 0/);
  });

  it("keeps app-version and SW_VERSION synchronized", () => {
    const layout = read("app/layout.tsx");
    const sw = read("public/sw.js");
    const layoutVer = layout.match(/name="app-version"\s+content="([^"]+)"/)?.[1];
    const swVer = sw.match(/const SW_VERSION = "([^"]+)";/)?.[1];
    assert.ok(layoutVer);
    assert.equal(swVer, layoutVer);
  });
});
