"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import { apiUrl } from "@/lib/config";
import { clusterForDay, streetInvitePath, titleSuburb, wedgeSuburbs, type GrowthSuburb } from "@/lib/brisbane";

export function DensityBoard() {
  const [suburbs, setSuburbs] = useState<GrowthSuburb[]>([]);
  const [state, setState] = useState<"loading" | "ready" | "unavailable">("loading");

  useEffect(() => {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), 8000);
    fetch(apiUrl("/api/growth/brisbane"), { signal: controller.signal })
      .then((r) => (r.ok ? r.json() : null))
      .then((d) => {
        if (controller.signal.aborted) return;
        if (d?.suburbs) {
          setSuburbs(d.suburbs);
          setState("ready");
        } else {
          setState("unavailable");
        }
      })
      .catch(() => {
        setState("unavailable");
      })
      .finally(() => clearTimeout(timer));
    return () => {
      clearTimeout(timer);
      controller.abort();
    };
  }, []);

  const closest = [...suburbs]
    .filter((s) => (s.containers ?? 0) > 0 || (s.households ?? 0) > 0 || s.live)
    .sort((a, b) =>
      (b.containers ?? 0) - (a.containers ?? 0)
      || (b.households ?? 0) - (a.households ?? 0)
      || Number(Boolean(b.live)) - Number(Boolean(a.live))
      || a.suburb.localeCompare(b.suburb),
    )
    .slice(0, 8);

  if (state === "loading") {
    return <p className="text-[13px] text-slate-400 mb-8">Checking recent Brisbane suburb activity…</p>;
  }

  if (state === "unavailable") {
    return (
      <p className="text-[13px] text-slate-400 mb-8">
        Suburb activity loads when the API is reachable. Scan at home for 10¢ and tap Request Pickup whenever your bags are full — nearby opted-in homes within 3 km pool automatically for a local Runner.
      </p>
    );
  }

  if (closest.length === 0) {
    const wedge = wedgeSuburbs().slice(0, 8);
    return (
      <div className="mb-10">
        <p className="text-[13px] text-slate-500 mb-3">
          No scanned containers yet. Start scanning in your suburb — tap Request Pickup whenever your bags are full to pool within 3 km.
        </p>
        <div className="flex flex-wrap gap-2">
          {wedge.map((s) => (
            <Link
              key={s.slug}
              href={`/brisbane/${s.slug}`}
              className="inline-flex items-center min-h-[40px] text-[13px] font-semibold text-violet-800 bg-violet-50 border border-violet-200 rounded-full px-3.5 py-2 hover:border-violet-400"
            >
              {s.name}
            </Link>
          ))}
        </div>
      </div>
    );
  }

  return (
    <div className="mb-10">
      <h2 className="text-[12px] uppercase tracking-wider text-slate-400 font-semibold mb-3">Active Brisbane suburbs</h2>
      <ul className="space-y-2">
        {closest.map((s) => {
          const day = clusterForDay(s);
          const label = titleSuburb(s.suburb);
          const have = s.containers ?? 0;
          const homes = s.households ?? 0;
          const statusLabel = have > 0
            ? `${have.toLocaleString()} pending`
            : s.live
              ? "Active"
              : `${homes} home${homes === 1 ? "" : "s"}`;
          return (
            <li key={s.suburb}>
              <Link href={streetInvitePath({ suburb: s.suburb, day: day?.day ?? s.bestDay, dayName: day?.dayName ?? s.bestDayName })} className="flex items-center justify-between border border-slate-200 rounded-xl px-3 py-3 hover:border-violet-400">
                <span className="text-[14px] font-semibold text-slate-900">{label}</span>
                <span className="text-[12px] text-slate-500 tabular-nums">
                  {statusLabel}
                </span>
              </Link>
            </li>
          );
        })}
      </ul>
    </div>
  );
}
