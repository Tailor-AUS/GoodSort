import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";

const ROOT = new URL("..", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");

function read(rel: string): string {
  return fs.readFileSync(path.join(ROOT, rel), "utf8");
}

describe("Pass 49 — public marketing, suburb, flyer & guide on-demand alignment", () => {
  it("aligns MarketingHome and SortAnimation to pure Request Pickup + 3 km pooling and adds Runner recruitment CTA", () => {
    const home = read("app/components/marketing/marketing-home.tsx");
    assert.match(home, /Opt in when your bags are full — no weekly bin schedule, no depot queue/);
    assert.match(home, /Sign in or create your account →/);
    assert.match(home, /title="Request pickup when full"/);
    assert.match(home, /Drive as a Runner/);
    assert.match(home, /href="\/runner\/signup"/);
    assert.match(home, /Founding streets open · 3 km on-demand/);
    assert.match(home, /Active area · opt in when bags are full/);
    assert.doesNotMatch(home, /suburb volume unlocks a driver trip/i);

    const board = read("app/components/marketing/density-board.tsx");
    assert.match(board, /Active Brisbane suburbs/);
    assert.match(board, /pending/);
    assert.doesNotMatch(board, /Closest to a volume run|Ready to run/i);

    const brisbaneLib = read("lib/brisbane.ts");
    assert.match(brisbaneLib, /tap Request Pickup/);
    assert.doesNotMatch(brisbaneLib, /has enough scanned containers for a The Good Sort volume run/i);

    const anim = read("app/components/shared/sort-animation.tsx");
    assert.match(anim, /Step 3 · On-demand 3 km pickup/);
    assert.match(anim, /Tap Request Pickup · Runner dispatched/);
    assert.match(anim, /Scan indoors · opt in when full/);
  });

  it("aligns /flyer, /guides/containers-for-change-brisbane, /brisbane, and seo.ts to on-demand 3 km pooling", () => {
    const flyer = read("app/flyer/page.tsx");
    assert.match(flyer, /2\. Request pickup/);
    assert.match(flyer, /3 km pool/);
    assert.match(flyer, /No weekly bin day/);

    const guide = read("app/guides/containers-for-change-brisbane/page.tsx");
    assert.match(guide, /When a Runner actually comes/);
    assert.match(guide, /opted-in homes within 3 km pool/i);
    assert.match(guide, /Drive as a local Runner/);

    const brisbane = read("app/brisbane/page.tsx");
    assert.match(brisbane, /Drive on demand as a Brisbane Runner/);
    assert.match(brisbane, /within 3 km pool/);

    const suburbPage = read("app/brisbane/[suburb]/page.tsx");
    assert.match(suburbPage, /Opt in when your bags are full — nearby homes within 3 km pool automatically/);

    const seo = read("app/seo.ts");
    assert.match(seo, /Tap Request Pickup when your bags are full/);
  });

  it("locks app-version and SW_VERSION at 20261112-qa-pass52", () => {
    const layout = read("app/layout.tsx");
    const sw = read("public/sw.js");
    assert.match(layout, /name="app-version"\s+content="20261112-qa-pass52"/);
    assert.match(sw, /const SW_VERSION = "20261112-qa-pass52";/);
  });
});
