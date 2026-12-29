"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { Users, ChevronRight, ArrowLeft } from "lucide-react";
import { apiUrl, authHeaders, clearAuth, hasValidToken, readStoredProfile, readStoredProfileId } from "@/lib/config";
import { inviteMessage, residentialNeedsStreet, sameSuburb, streetInviteUrl, streetStatsForViewer, titleSuburb, type GrowthSuburb } from "@/lib/brisbane";
import { Logo } from "@/app/components/shared/logo";
import { InviteActions } from "@/app/components/shared/invite-actions";
import { GlassBackdrop } from "@/app/components/shared/glass-backdrop";

export default function InvitePage() {
  const router = useRouter();
  const [signedOutPreview, setSignedOutPreview] = useState(false);
  const [needsAddress, setNeedsAddress] = useState(false);
  const [suburb, setSuburb] = useState<string | null>(null);
  const [binDay, setBinDay] = useState<number | null>(null);
  const [growth, setGrowth] = useState<GrowthSuburb | null>(null);
  const [building, setBuilding] = useState(false);
  const [profileId, setProfileId] = useState<string | undefined>(undefined);
  const [network, setNetwork] = useState<{ sortersCount: number; referredContainers: number; totalNetworkPoints?: number } | null>(null);
  const inviteUrl = streetInviteUrl({ suburb, day: binDay, profileId });

  useEffect(() => {
    const pid = readStoredProfileId();
    setProfileId(pid);
    if (pid) {
      fetch(apiUrl(`/api/profiles/${pid}/network`), { headers: authHeaders() })
        .then((r) => (r.ok ? r.json() : null))
        .then((d) => { if (d) setNetwork(d); })
        .catch(() => {});
    }
    async function loadInviteContext() {
      const profile = readStoredProfile();
      let hhId = typeof profile.householdId === "string" && profile.householdId ? profile.householdId : "";
      if (!hhId && hasValidToken()) {
        const meRes = await fetch(apiUrl("/api/profiles/me/payout"), { headers: authHeaders() }).catch(() => null);
        if (meRes?.status === 401) {
          clearAuth();
          router.replace("/login?next=/invite");
          return;
        }
        const me = meRes && meRes.ok ? await meRes.json().catch(() => null) : null;
        if (me && typeof me.householdId === "string" && me.householdId) {
          hhId = me.householdId;
          profile.householdId = hhId;
          try { localStorage.setItem("goodsort_profile", JSON.stringify(profile)); } catch { /* ignore */ }
        }
      }
      if (!hhId) {
        if (hasValidToken()) {
          // Signed-in members without a saved street still have a personal referral link
          // via their profileId — keep them on /invite instead of bouncing away to /onboard.
          setNeedsAddress(true);
          return;
        }
        setSignedOutPreview(true);
        return;
      }
      try {
        const [hhRes, g] = await Promise.all([
          fetch(apiUrl(`/api/households/${hhId}`), { headers: authHeaders() }),
          fetch(apiUrl("/api/growth/brisbane")).then((r) => (r.ok ? r.json() : null)),
        ]);
        if (hhRes.status === 401) {
          clearAuth();
          router.replace("/login?next=/invite");
          return;
        }
        const hh = hhRes.ok ? await hhRes.json().catch(() => null) : null;
        if (residentialNeedsStreet(hh)) {
          setNeedsAddress(true);
          return;
        }
        if (hh?.suburb) setSuburb(hh.suburb);
        if (hh?.councilCollectionDay != null) setBinDay(hh.councilCollectionDay);
        setBuilding(hh?.type === "unit_complex");
        const match = g?.suburbs?.find((s: GrowthSuburb) => sameSuburb(s.suburb, hh?.suburb));
        if (match) setGrowth(match);
      } catch {
        /* ignore */
      }
    }
    void loadInviteContext();
  }, [router]);

  const cluster = streetStatsForViewer(growth, binDay, !building);
  const needed = cluster.needed;
  const waiting = cluster.households;
  const dayLive = cluster.live;
  const message = inviteMessage(inviteUrl, suburb, {
    dayName: cluster?.dayName,
    containers: cluster.containers,
    households: waiting,
    needed,
    live: dayLive,
  });

  if (signedOutPreview) {
    return (
      <div className="relative min-h-dvh overflow-x-clip flex flex-col items-center justify-center px-5 py-8 text-white">
        <GlassBackdrop />
        <div className="relative z-10 w-full max-w-sm">
          <div className="flex items-center justify-between mb-5">
            <Link
              href="/"
              className="inline-flex items-center gap-1.5 min-h-[44px] rounded-full liquid-glass-pill px-3.5 py-2 text-[13px] font-semibold text-white hover:bg-white/25"
            >
              <ArrowLeft className="w-4 h-4" /> Home
            </Link>
            <Link href="/" aria-label="The Good Sort home">
              <Logo size="sm" dark />
            </Link>
          </div>

          <div className="rounded-[28px] liquid-glass p-6 text-center">
            <div className="w-14 h-14 rounded-2xl bg-emerald-400/25 border border-emerald-200/50 flex items-center justify-center mx-auto mb-4 shadow-inner">
              <Users className="w-7 h-7 text-emerald-100" />
            </div>
            <h1 className="text-2xl font-display font-extrabold text-white glass-text-shadow mb-2">
              Invite neighbours, unlock your suburb
            </h1>
            <p className="text-[14px] text-white/90 leading-relaxed mb-5">
              Opted-in homes within 3 km pool automatically for a local Runner whenever bags are full — no weekly bin schedule. Share your personal link to earn <strong>+100 Good Sort Points</strong> when a neighbour joins plus <strong>+1 point</strong> on every container they sort.
            </p>
            <Link
              href="/login?next=/invite"
              className="w-full min-h-[48px] rounded-xl bg-gradient-to-b from-emerald-500 to-emerald-600 text-white font-extrabold text-[15px] shadow-lg shadow-emerald-950/30 flex items-center justify-center mb-3"
            >
              Sign in for your personal link
            </Link>
            <Link
              href="/flyer"
              className="flex items-center justify-center min-h-[44px] rounded-full liquid-glass-pill px-4 py-2 text-[13px] font-semibold text-white hover:bg-white/25"
            >
              Print Home Sorting Guide &amp; Street Flyer →
            </Link>
          </div>
        </div>
      </div>
    );
  }

  return (
    <div className="relative min-h-dvh overflow-x-clip flex flex-col items-center justify-center px-5 py-8 text-white">
      <GlassBackdrop />
      <div className="relative z-10 w-full max-w-sm">
        <div className="flex items-center justify-between mb-5">
          <Link
            href="/sort"
            className="inline-flex items-center gap-1.5 min-h-[44px] rounded-full liquid-glass-pill px-3.5 py-2 text-[13px] font-semibold text-white hover:bg-white/25"
          >
            <ArrowLeft className="w-4 h-4" /> Back
          </Link>
          <Logo size="sm" dark />
        </div>

        <div className="rounded-[28px] liquid-glass p-6">
          <div className="w-14 h-14 rounded-2xl bg-emerald-400/25 border border-emerald-200/50 flex items-center justify-center mx-auto mb-4 shadow-inner">
            <Users className="w-7 h-7 text-emerald-100" />
          </div>
          <h1 className="text-2xl font-display font-extrabold text-white glass-text-shadow text-center mb-2">
            {needsAddress
              ? "Share your personal link"
              : building
              ? (dayLive ? `${titleSuburb(suburb ?? "")} volume can unlock` : "Invite houses to scan")
              : (dayLive ? `${titleSuburb(suburb ?? "")} can unlock` : "Build suburb volume")}
          </h1>
          <p className="text-[14px] text-white/85 text-center leading-relaxed mb-6">
            {needsAddress
              ? "Your personal referral link is ready. Share it with Brisbane neighbours to earn +100 Good Sort Points when they join plus +1 point on every container they sort."
              : building
              ? (dayLive
                ? "On-demand Runner runs are ready nearby. Common-area pickups are still phase 2. Invite more houses to grow your 3 km pool."
                : `${waiting} house${waiting === 1 ? "" : "s"} scanning near ${suburb ? titleSuburb(suburb) : "your suburb"}. Invite nearby homes to opt in when bags are full.`)
              : (dayLive
              ? "Local Runner runs are ready nearby. Tap Request Pickup when your bags are full and invite neighbours to pool pickups."
              : `${cluster.containers} container${cluster.containers === 1 ? "" : "s"} scanned in ${suburb ? titleSuburb(suburb) : "your suburb"}. Opted-in homes within 3 km pool automatically for a local Runner.`)}
          </p>
          <div className="mb-3">
            <InviteActions
              url={inviteUrl}
              message={message}
              suburb={suburb ? titleSuburb(suburb) : null}
              containers={network?.referredContainers ?? cluster.containers}
            />
          </div>
          {needsAddress && (
            <Link
              href="/onboard"
              className="mb-3 flex items-center justify-center min-h-[44px] rounded-xl bg-emerald-500/30 border border-emerald-200/50 px-4 py-2 text-center text-[13px] font-bold text-white hover:bg-emerald-500/45"
            >
              Add your Brisbane pickup address →
            </Link>
          )}
          {network && (
            <div className="mb-4 rounded-2xl liquid-glass-emerald px-3.5 py-2.5 text-center text-[12px] font-semibold text-white">
              Your neighbour network: {network.sortersCount} sorter{network.sortersCount === 1 ? "" : "s"} · {network.referredContainers} container{network.referredContainers === 1 ? "" : "s"} ·{" "}
              <span className="whitespace-nowrap text-emerald-200 font-bold">
                +{(network.totalNetworkPoints ?? network.sortersCount * 100 + network.referredContainers).toLocaleString()} PTS
              </span>
            </div>
          )}
          <p className="text-[12px] text-white/85 text-center leading-relaxed mb-4">
            +100 Good Sort Points when a neighbour joins · +1 bonus point on every container they sort.
          </p>
          <Link
            href="/flyer"
            className="flex items-center justify-center min-h-[44px] rounded-full liquid-glass-pill px-4 py-2 text-center text-[13px] font-semibold text-white hover:bg-white/25 mb-3"
          >
            Print Home Sorting Guide &amp; Street Flyer →
          </Link>
          <button
            type="button"
            onClick={() => router.push("/sort")}
            className="w-full min-h-[44px] text-white/90 hover:text-white font-semibold text-[14px] py-2.5 flex items-center justify-center gap-1"
          >
            Continue to scan <ChevronRight className="w-4 h-4" />
          </button>
        </div>
      </div>
    </div>
  );
}
