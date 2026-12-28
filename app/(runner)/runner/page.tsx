"use client";

import { useState, useCallback, useEffect, useRef } from "react";
import Link from "next/link";
import {
  type User, type SortBin, type Depot,
} from "@/lib/store";
import { getUserApi, getDepotsApi, getBinsApi } from "@/lib/store-api";
import type { MarketplaceRun, RunDetail, RunnerEarnings, LeaderboardEntry, DiscrepancyCode } from "@/lib/marketplace";
import {
  getRunnerProfile, getAvailableRuns, getActiveRun,
  claimRun, startRun, releaseRun, arriveAtStop, pickupStop, skipStop,
  deliverRun, completeRun, getRunnerEarnings, getLeaderboard,
  sendHeartbeat,
} from "@/lib/marketplace-api";
import { MapView } from "@/app/components/shared/map-view";
import { RunnerSheet } from "./components/runner-sheet";
import { AccountButton } from "@/app/components/shared/account-button";
import { AccountPanel } from "@/app/components/shared/account-panel";
import { GlassBackdrop } from "@/app/components/shared/glass-backdrop";
import { Logo } from "@/app/components/shared/logo";

export default function RunnerApp() {
  const [user, setUser] = useState<User | null>(null);
  const [hasRunnerProfile, setHasRunnerProfile] = useState<boolean | null>(null);
  const [runnerApprovalStatus, setRunnerApprovalStatus] = useState<"approved" | "pending" | "suspended">("approved");
  const [loading, setLoading] = useState(true);
  const [bins, setBins] = useState<SortBin[]>([]);
  const [depot, setDepot] = useState<Depot | null>(null);
  const [showAccount, setShowAccount] = useState(false);

  // Marketplace state
  const [availableRuns, setAvailableRuns] = useState<MarketplaceRun[]>([]);
  const [activeRun, setActiveRun] = useState<RunDetail | null>(null);
  const [earnings, setEarnings] = useState<RunnerEarnings | null>(null);
  const [leaderboard, setLeaderboardData] = useState<LeaderboardEntry[]>([]);
  const [runnerId, setRunnerId] = useState<string | undefined>();
  // Every marketplace call returns null on any failure — offline, 4xx, 5xx
  // alike. Without somewhere to put that, a failed pickup was a no-op: the tap
  // did nothing, said nothing, and the stop went unrecorded. At settle the
  // driver is not paid for it and the household's credit never clears.
  const [actionError, setActionError] = useState<string | null>(null);
  const [userLat, setUserLat] = useState(-27.4810);
  const [userLng, setUserLng] = useState(153.0230);
  const [hasRealLocation, setHasRealLocation] = useState(false);
  const coordsRef = useRef({ lat: -27.4810, lng: 153.0230 });
  const lastStateCoordsRef = useRef<{ lat: number; lng: number } | null>(null);
  const heartbeatRef = useRef<NodeJS.Timeout>(undefined);

  const refreshData = useCallback(async () => {
    const [apiUser, apiBins, apiDepots] = await Promise.all([
      getUserApi().catch(() => null),
      getBinsApi().catch(() => []),
      getDepotsApi().catch(() => []),
    ]);

    const currentUser = apiUser;
    if (!currentUser) return;
    setUser(currentUser);
    setBins(apiBins);
    setDepot(apiDepots[0] || null);

    // Check whether the member has explicitly registered a Runner profile.
    // Visiting /runner must NEVER silently auto-enroll a Home Sorter as a Runner
    // or start posting location heartbeats without vehicle/terms consent.
    const runnerProfile = await getRunnerProfile(currentUser.id).catch(() => null);
    setHasRunnerProfile(Boolean(runnerProfile));
    if (!runnerProfile) {
      setRunnerId(undefined);
      setRunnerApprovalStatus("approved");
      return;
    }
    setRunnerId(runnerProfile.id);
    setRunnerApprovalStatus(runnerProfile.approvalStatus ?? "approved");

    // Load marketplace data in parallel using the runner's configured service radius
    const [runs, active, earningsData, boardData] = await Promise.all([
      getAvailableRuns(userLat, userLng, runnerProfile.serviceRadiusKm).catch(() => []),
      getActiveRun().catch(() => null),
      getRunnerEarnings().catch(() => null),
      getLeaderboard().catch(() => []),
    ]);

    setAvailableRuns(runs);
    setActiveRun(active);
    setEarnings(earningsData);
    setLeaderboardData(boardData);
  }, [userLat, userLng]);

  // Watch user location so transient timeouts do not disable heartbeats for the session.
  // Throttle React state updates to avoid re-fetching marketplace runs on tiny GPS jitter.
  useEffect(() => {
    if (typeof navigator === "undefined" || !navigator.geolocation) return;
    const watchId = navigator.geolocation.watchPosition(
      (pos) => {
        const nextLat = pos.coords.latitude;
        const nextLng = pos.coords.longitude;
        coordsRef.current = { lat: nextLat, lng: nextLng };
        const prev = lastStateCoordsRef.current;
        if (
          !prev ||
          Math.abs(nextLat - prev.lat) > 0.002 ||
          Math.abs(nextLng - prev.lng) > 0.002
        ) {
          lastStateCoordsRef.current = { lat: nextLat, lng: nextLng };
          setUserLat(nextLat);
          setUserLng(nextLng);
        }
        setHasRealLocation(true);
      },
      () => {},
      { enableHighAccuracy: false, timeout: 15000, maximumAge: 60000 }
    );
    return () => navigator.geolocation.clearWatch(watchId);
  }, []);

  // Initial data load
  useEffect(() => {
    refreshData().then(() => setLoading(false));
  }, [refreshData]);

  // Location heartbeat every 60s when authenticated as an approved enrolled Runner
  // with a real geolocation fix (never persist placeholder default Brisbane coords).
  useEffect(() => {
    if (!user || !hasRunnerProfile || runnerApprovalStatus !== "approved" || !hasRealLocation) return;
    heartbeatRef.current = setInterval(() => {
      sendHeartbeat(coordsRef.current.lat, coordsRef.current.lng, true).catch(() => {});
    }, 60000);

    // Send initial heartbeat
    sendHeartbeat(coordsRef.current.lat, coordsRef.current.lng, true).catch(() => {});

    return () => {
      if (heartbeatRef.current) clearInterval(heartbeatRef.current);
      sendHeartbeat(coordsRef.current.lat, coordsRef.current.lng, false).catch(() => {}); // Go offline
    };
  }, [user, hasRunnerProfile, runnerApprovalStatus, hasRealLocation]);

  // ── Marketplace Actions ──

  const handleClaim = useCallback(async (runId: string) => {
    const result = await claimRun(runId);
    if (!result) {
      // Silence here is the worst of the set: another runner may have taken it,
      // and a driver who thinks they hold a run will drive to it for nothing.
      setActionError("Could not claim that run. Someone may have taken it — pull down to refresh the list.");
      return;
    }
    setActionError(null);
    {
      setActiveRun(result);
      setAvailableRuns((prev) => prev.filter((r) => r.id !== runId));
    }
  }, []);

  const handleStart = useCallback(async () => {
    if (!activeRun) return;
    const result = await startRun(activeRun.id);
    if (!result) {
      setActionError("Could not start the run. Check your signal and try again.");
      return;
    }
    setActionError(null);
    setActiveRun(result);
  }, [activeRun]);

  const handleRelease = useCallback(async () => {
    if (!activeRun) return;
    const released = await releaseRun(activeRun.id);
    if (!released) {
      setActionError("Could not release the run. Check your signal and try again.");
      return;
    }
    setActionError(null);
    setActiveRun(null);
    await refreshData();
  }, [activeRun, refreshData]);

  const handleArrive = useCallback(async (stopId: string) => {
    if (!activeRun) return;
    const arrived = await arriveAtStop(activeRun.id, stopId);
    if (!arrived) {
      setActionError("Could not record arriving at that stop. Check your signal and try again.");
      return;
    }
    setActionError(null);
    // Refresh active run to get updated stop status
    const updated = await getActiveRun();
    if (updated) setActiveRun(updated);
  }, [activeRun]);

  const handlePickup = useCallback(async (
    stopId: string,
    count: number,
    photoUrl?: string,
    discrepancy?: { contaminationFlag?: boolean; discrepancyCode?: DiscrepancyCode; discrepancyNote?: string }
  ) => {
    if (!activeRun) return;
    const result = await pickupStop(activeRun.id, stopId, count, photoUrl, discrepancy);
    if (!result) {
      setActionError("That pickup did not save. Check your signal and tap it again — you will not be paid for a stop we never recorded.");
      return;
    }
    setActionError(null);
    setActiveRun(result);
  }, [activeRun]);

  const handleSkip = useCallback(async (stopId: string) => {
    if (!activeRun) return;
    const result = await skipStop(activeRun.id, stopId);
    if (!result) {
      setActionError("Could not skip that stop. Check your signal and try again.");
      return;
    }
    setActionError(null);
    setActiveRun(result);
  }, [activeRun]);

  const handleDeliver = useCallback(async () => {
    if (!activeRun) return;
    const result = await deliverRun(activeRun.id);
    if (!result) {
      setActionError("Could not mark the run as delivering. Check your signal and try again.");
      return;
    }
    setActionError(null);
    setActiveRun(result);
  }, [activeRun]);

  const handleComplete = useCallback(async (
    depotVerifiedContainers?: number,
    coexDocketRef?: string
  ): Promise<{ earned: number; containers: number } | null> => {
    if (!activeRun) return null;
    let current = activeRun;
    if (current.status === "delivering") {
      const completed = await completeRun(current.id, depotVerifiedContainers, coexDocketRef);
      if (!completed) {
        setActionError("Could not record depot drop-off. Check your signal and try again.");
        return null;
      }
      current = completed;
    }

    const recordedContainers = current.depotVerifiedContainers ?? current.actualContainers ?? current.estimatedContainers;
    const estEarned = recordedContainers * current.perContainerCents;
    setActionError(null);
    setActiveRun(null);
    await refreshData();
    return { earned: estEarned, containers: recordedContainers };
  }, [activeRun, refreshData]);

  if (loading) {
    return (
      <div className="relative h-dvh flex items-center justify-center overflow-hidden text-white">
        <GlassBackdrop />
        <div className="relative z-10 rounded-full liquid-glass-pill px-5 py-2.5 text-white/90 text-sm font-semibold">
          Loading...
        </div>
      </div>
    );
  }

  if (!user) {
    return (
      <div className="relative min-h-dvh flex items-center justify-center overflow-x-clip px-5 py-8 text-white">
        <GlassBackdrop />
        <div className="relative z-10 w-full max-w-sm">
          <div className="flex justify-center mb-5"><Logo size="md" dark /></div>
          <div className="rounded-[28px] liquid-glass p-6 text-center">
            <p className="text-[11px] font-bold uppercase tracking-[0.14em] text-emerald-200 mb-2">
              Suburb Runner · Brisbane
            </p>
            <h1 className="text-2xl font-display font-extrabold text-white glass-text-shadow mb-2">
              Sign in to run suburb drops
            </h1>
            <p className="text-[13px] text-white/85 leading-relaxed mb-6">
              Register as a Brisbane Runner or sign in to claim on-demand 3 km pickup runs, scan kerbside QR bag tags, and get paid via PayID or BSB.
            </p>
            <Link
              href="/runner/signup"
              className="w-full bg-gradient-to-b from-emerald-500 to-emerald-600 text-white font-extrabold py-4 rounded-2xl text-[15px] shadow-lg shadow-emerald-950/30 flex items-center justify-center min-h-[48px] mb-3"
            >
              Register as Runner
            </Link>
            <div className="flex items-center justify-center gap-4 text-[13px] font-semibold">
              <Link href="/login" className="text-white/90 hover:text-white py-2 min-h-[44px] flex items-center">
                Sign in
              </Link>
              <span className="text-white/35">·</span>
              <Link href="/marketplace" className="text-emerald-200 hover:text-white py-2 min-h-[44px] flex items-center">
                Suburb map
              </Link>
            </div>
          </div>
        </div>
      </div>
    );
  }

  if (hasRunnerProfile === false) {
    return (
      <div className="relative min-h-dvh flex items-center justify-center overflow-x-clip px-5 py-8 text-white">
        <GlassBackdrop />
        <div className="relative z-10 w-full max-w-sm">
          <div className="flex justify-center mb-5"><Logo size="md" dark /></div>
          <div className="rounded-[28px] liquid-glass p-6 text-center">
            <p className="text-[11px] font-bold uppercase tracking-[0.14em] text-emerald-200 mb-2">
              Suburb Runner · Brisbane
            </p>
            <h1 className="text-2xl font-display font-extrabold text-white glass-text-shadow mb-2">
              Become a Suburb Runner
            </h1>
            <p className="text-[13px] text-white/85 leading-relaxed mb-6">
              Add your vehicle details first to claim on-demand 3 km pickup runs, scan kerbside QR bag tags, and earn driver bounties.
            </p>
            <Link
              href="/runner/signup"
              className="w-full bg-gradient-to-b from-emerald-500 to-emerald-600 text-white font-extrabold py-4 rounded-2xl text-[15px] shadow-lg shadow-emerald-950/30 flex items-center justify-center min-h-[48px] mb-3"
            >
              Register your vehicle
            </Link>
            <div className="flex items-center justify-center gap-4 text-[13px] font-semibold">
              <Link href="/sort" className="text-white/90 hover:text-white py-2 min-h-[44px] flex items-center">
                Back to home sorting
              </Link>
              <span className="text-white/35">·</span>
              <Link href="/marketplace" className="text-emerald-200 hover:text-white py-2 min-h-[44px] flex items-center">
                Suburb map
              </Link>
            </div>
          </div>
        </div>
      </div>
    );
  }

  // Build centroid markers for map from available runs
  const runCentroids = availableRuns.map((r) => ({
    id: r.id,
    lat: r.centroidLat,
    lng: r.centroidLng,
    label: r.areaName,
    containers: r.estimatedContainers,
    pricingTier: r.pricingTier,
  }));

  return (
    <div className="h-dvh relative">
      <MapView
        mode="collect"
        bins={bins}
        depot={depot}
        runCentroids={runCentroids}
        activeRunStops={activeRun?.stops}
        onMapTap={() => {}}
      />

      {runnerApprovalStatus !== "approved" && (
        <div
          role="status"
          className={`fixed left-1/2 -translate-x-1/2 z-[55] max-w-sm w-[92%] text-[13px] font-semibold px-4 py-3 rounded-2xl shadow-xl border ${
            runnerApprovalStatus === "suspended"
              ? "bg-red-50 text-red-900 border-red-200"
              : "bg-amber-50 text-amber-950 border-amber-200"
          }`}
          style={{ top: "calc(env(safe-area-inset-top, 16px) + 3.5rem)" }}
        >
          {runnerApprovalStatus === "suspended"
            ? "Your runner account is paused. Email hello@thegoodsort.org if you need help."
            : "Your runner profile is pending ops approval. You'll be able to claim Brisbane runs once verified."}
        </div>
      )}

      {actionError && (
        <div
          role="alert"
          className="fixed left-1/2 -translate-x-1/2 z-[60] max-w-sm w-[92%] bg-red-600 text-white text-[13px] font-semibold px-4 py-3 rounded-2xl shadow-xl"
          style={{ top: "calc(env(safe-area-inset-top, 16px) + 3.5rem)" }}
        >
          {actionError}
          <button
            type="button"
            onClick={() => setActionError(null)}
            className="ml-3 underline font-bold"
          >
            Dismiss
          </button>
        </div>
      )}

      <div className="fixed z-30" style={{ top: "calc(env(safe-area-inset-top, 16px) + 0.5rem)", left: "1rem" }}>
        <AccountButton onClick={() => setShowAccount(true)} />
      </div>

      <RunnerSheet
        user={user}
        availableRuns={availableRuns}
        activeRun={activeRun}
        earnings={earnings}
        leaderboard={leaderboard}
        runnerId={runnerId}
        loading={loading}
        onClaim={handleClaim}
        onStart={handleStart}
        onRelease={handleRelease}
        onArrive={handleArrive}
        onPickup={handlePickup}
        onSkip={handleSkip}
        onDeliver={handleDeliver}
        onComplete={handleComplete}
        onDataUpdate={refreshData}
      />

      <AccountPanel user={user} open={showAccount} onClose={() => { setShowAccount(false); refreshData(); }} onRefresh={refreshData} />
    </div>
  );
}
