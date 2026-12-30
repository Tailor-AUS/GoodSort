import { test } from "node:test";
import assert from "node:assert/strict";

import {
  CENTS_PER_CONTAINER,
  LAUNCH_BONUS_CONTAINERS,
  formatCredit,
  launchBonusHeadline,
  launchBonusNote,
} from "./credit.ts";

import {
  LIVE_VOLUME_THRESHOLD,
  canonicalSuburb,
  dayClusterStats,
  householdCountsTowardUnlock,
  inviteMessage,
  rankByUnlockProximity,
  residentialNeedsStreet,
  streetInvitePath,
  streetStatsForViewer,
  type GrowthSuburb,
} from "./brisbane.ts";

/**
 * First tests on the frontend. They cover the two things it gets wrong in ways
 * nobody notices: the numbers it tells a member about their own money and
 * progress, and the claims it makes about the Containers for Change scheme.
 *
 * Both of these have already shipped broken. `justYouStats` reported
 * `households: 1` to a member the server was not counting at all, so one screen
 * said 1 and another said 0 about the single fact in dispute. And a legacy row
 * holding the literal string "BRISBANE" passed a non-empty suburb check, which
 * left that member with no redirect and no prompt — invisible and unwarned.
 */

// ── What a member is told they earned ──────────────────────────────────────

test("credit under a dollar stays in cents, and a dollar or more becomes dollars", () => {
  assert.equal(formatCredit(5), "5¢");
  assert.equal(formatCredit(99), "99¢");
  assert.equal(formatCredit(100), "$1.00");
  assert.equal(formatCredit(120), "$1.20");
});

test("no credit is never rendered as a negative or a bare number", () => {
  assert.equal(formatCredit(0), "0¢");
  assert.equal(formatCredit(-5), "0¢");
  assert.equal(formatCredit(Number.NaN), "0¢");
});

test("the bonus headline disappears the moment ops turns the promotion off", () => {
  // The homepage renders whatever this returns. If it kept producing copy at
  // cap 0 the site would advertise a promotion that no longer pays, which is
  // the one direction of this bug that is a false promise about money.
  assert.equal(launchBonusHeadline(0), null);
  assert.equal(launchBonusHeadline(LAUNCH_BONUS_CONTAINERS), null);
  assert.equal(launchBonusHeadline(null), null);
  assert.equal(launchBonusHeadline(undefined), null);
  assert.equal(launchBonusHeadline(-1), null);

  assert.equal(CENTS_PER_CONTAINER, 10);
  assert.match(launchBonusHeadline(20)!, /double credit/i);
  assert.match(launchBonusHeadline(20)!, /\b20\b/);
});

test("the per-member bonus note stops once a member has used the bonus up", () => {
  assert.equal(launchBonusNote(0), null);
  assert.equal(launchBonusNote(null), null);
  assert.match(launchBonusNote(1)!, /\b1 container\b/);
  assert.match(launchBonusNote(3)!, /\b3 containers\b/);
});

// ── The claim gate ─────────────────────────────────────────────────────────

test("no member-facing copy describes our credit as the scheme refund", () => {
  // The 10¢ sorting credit is a private reward paid by The Good Sort after
  // pickup and verification — The Good Sort is not an approved Containers for
  // Change refund point. Copy that invokes the scheme is a false claim about
  // a government scheme, so this asserts on generated strings directly.
  const generated = [
    launchBonusHeadline(20),
    launchBonusNote(5),
    inviteMessage("https://thegoodsort.org/s/moorooka", "MOOROOKA", {
      dayName: "Wednesday",
      containers: 10,
      households: 2,
      needed: LIVE_VOLUME_THRESHOLD - 10,
      live: false,
    }),
    inviteMessage("https://thegoodsort.org/s/moorooka", "MOOROOKA", {
      dayName: "Wednesday",
      containers: LIVE_VOLUME_THRESHOLD,
      households: 30,
      needed: 0,
      live: true,
    }),
  ].filter((s): s is string => typeof s === "string");

  assert.ok(generated.length >= 4, "expected copy to actually be generated");

  for (const copy of generated) {
    assert.doesNotMatch(copy, /containers for change|scheme refund|refund scheme/i,
      `copy invokes the scheme: ${JSON.stringify(copy)}`);
  }
});

// ── Progress a member is shown about their own suburb ──────────────────────

test("a member the server does not count is never shown a household of 1", () => {
  // This is the fabrication that shipped: one screen said 1, the server said 0.
  // A viewer who does not count toward unlock must see zero, not themselves.
  const uncounted = streetStatsForViewer(null, null, false);
  assert.equal(uncounted.households, 0);
  assert.equal(uncounted.containers, 0);
  assert.equal(uncounted.live, false);
  assert.equal(uncounted.needed, LIVE_VOLUME_THRESHOLD);

  // A member who does count is the one case where "just you" is honest.
  const counted = streetStatsForViewer(null, null, true);
  assert.equal(counted.households, 1);
  assert.equal(counted.live, false);
});

test("a viewer is never shown their suburb as unlocked when there is no cluster", () => {
  for (const counts of [true, false]) {
    assert.equal(streetStatsForViewer(null, null, counts).live, false);
    assert.equal(streetStatsForViewer(undefined, undefined, counts).live, false);
  }
});

test("split-day suburb volume never pairs single-day containers with suburb-wide needed", () => {
  const splitSuburb: GrowthSuburb = {
    suburb: "MOOROOKA",
    households: 5,
    containers: 900,
    live: false,
    needed: 100,
    bestDay: 3,
    bestDayName: "Wednesday",
    byDay: [
      { day: 3, dayName: "Wednesday", households: 3, containers: 500, live: false, needed: 100 },
      { day: 4, dayName: "Thursday", households: 2, containers: 400, live: false, needed: 100 },
    ],
  };

  // Wednesday viewer sees suburb-wide 900 + 100 = 1000, never 500 + 100.
  const wed = streetStatsForViewer(splitSuburb, 3, true);
  assert.equal(wed.containers, 900);
  assert.equal(wed.needed, 100);
  assert.equal(wed.containers + wed.needed, LIVE_VOLUME_THRESHOLD);
  assert.equal(wed.dayName, "Wednesday");

  // Friday viewer (0 Friday scans yet) still sees suburb-wide 900/1000, not 0/1000.
  const fri = streetStatsForViewer(splitSuburb, 5, true);
  assert.equal(fri.containers, 900);
  assert.equal(fri.needed, 100);
  assert.equal(fri.dayName, "Friday");

  // Suburb unlocked via 600 + 400 split ranks ahead of a single-day 700 suburb.
  const unlockedSplit: GrowthSuburb = {
    ...splitSuburb,
    containers: 1000,
    live: true,
    needed: 0,
    byDay: [
      { day: 3, dayName: "Wednesday", households: 3, containers: 600, live: true, needed: 0 },
      { day: 1, dayName: "Monday", households: 2, containers: 400, live: true, needed: 0 },
    ],
  };
  const singleDay700: GrowthSuburb = {
    suburb: "ANNERLEY",
    households: 4,
    containers: 700,
    live: false,
    needed: 300,
    bestDay: 2,
    bestDayName: "Tuesday",
    byDay: [{ day: 2, dayName: "Tuesday", households: 4, containers: 700, live: false, needed: 300 }],
  };
  const ranked = rankByUnlockProximity([singleDay700, unlockedSplit]);
  assert.equal(ranked[0].suburb, "MOOROOKA");
  assert.equal(dayClusterStats(unlockedSplit, 1)?.live, true);
  assert.equal(dayClusterStats(unlockedSplit, 1)?.containers, 1000);
});

// ── Who counts toward a run ────────────────────────────────────────────────

test("city-wide labels are not suburbs", () => {
  // Photon routinely returns "Brisbane" for an address. Treating it as a
  // cluster would pool unrelated members across the whole city.
  assert.equal(canonicalSuburb("Brisbane"), null);
  assert.equal(canonicalSuburb("BRISBANE"), null);
  assert.equal(canonicalSuburb("  brisbane "), null);
  assert.equal(canonicalSuburb(""), null);
  assert.equal(canonicalSuburb(null), null);
  assert.equal(canonicalSuburb("Moorooka"), "MOOROOKA");
});

test("a household only counts toward unlock when it is residential AND locatable", () => {
  assert.equal(householdCountsTowardUnlock({ type: "residential", suburb: "MOOROOKA" }), true);
  assert.equal(householdCountsTowardUnlock({ type: "unit_complex", suburb: "MOOROOKA" }), false);
  assert.equal(householdCountsTowardUnlock({ type: "residential", suburb: "BRISBANE" }), false);
  assert.equal(householdCountsTowardUnlock({ type: "residential", suburb: null }), false);
  assert.equal(householdCountsTowardUnlock(null), false);
});

test("a legacy BRISBANE row is treated as needing a suburb, not as complete", () => {
  // The silent variant: "BRISBANE" is non-empty, so a looser check returns
  // false here and the member gets no prompt and no redirect at all. They
  // scan into a number that will never move and nothing ever tells them.
  assert.equal(
    residentialNeedsStreet({ type: "residential", suburb: "BRISBANE", councilCollectionDay: 3 }),
    true,
  );
  assert.equal(
    residentialNeedsStreet({ type: "residential", suburb: "MOOROOKA", councilCollectionDay: 3 }),
    false,
  );
  // On-demand opt-in model: a real canonical suburb is complete even with no weekly council collection day.
  assert.equal(
    residentialNeedsStreet({ type: "residential", suburb: "MOOROOKA", councilCollectionDay: null }),
    false,
  );
  // Buildings do not unlock, so they are never "missing a street".
  assert.equal(
    residentialNeedsStreet({ type: "unit_complex", suburb: null, councilCollectionDay: null }),
    false,
  );
});

// ── Invites ────────────────────────────────────────────────────────────────

test("an invite for an unknown suburb degrades to the bare site, so callers must suppress it", () => {
  // Pinning the degraded value rather than pretending it cannot happen. The
  // components check canonicalSuburb before rendering a share control for
  // exactly this reason: a bare city-wide link was removed deliberately, and
  // this is the shape it would come back in.
  assert.equal(streetInvitePath({ suburb: null }), "/");
  assert.equal(streetInvitePath({ suburb: "BRISBANE" }), "/");

  const real = streetInvitePath({ suburb: "MOOROOKA", day: 3 });
  assert.notEqual(real, "/");
  assert.match(real, /moorooka/i);
});
