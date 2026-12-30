import type { Metadata } from "next";
import Link from "next/link";
import { BRISBANE_SUBURBS, wedgeSuburbs } from "@/lib/brisbane";
import { Logo } from "@/app/components/shared/logo";
import { DensityBoard } from "@/app/components/marketing/density-board";
import { SuburbFinder } from "@/app/components/marketing/suburb-finder";
import { GlassBackdrop } from "@/app/components/shared/glass-backdrop";

export const metadata: Metadata = {
  title: "Brisbane suburbs",
  description:
    "Scan eligible containers in your Brisbane suburb. Earn 10¢ each. Opt in when your bags are full — nearby homes within 3 km pool automatically for a local Runner.",
  alternates: { canonical: "/brisbane" },
};

export default function BrisbaneIndexPage() {
  const wedge = wedgeSuburbs();
  const rest = BRISBANE_SUBURBS.filter((s) => !s.wedge);
  return (
    <div className="relative min-h-dvh overflow-x-clip text-white">
      <GlassBackdrop />
      <div className="relative z-10 px-5 py-8 pb-14 max-w-3xl mx-auto">
        <div className="flex items-center justify-between mb-6">
          <Link href="/" aria-label="The Good Sort home">
            <Logo size="sm" dark />
          </Link>
          <div className="flex items-center gap-2">
            <Link
              href="/marketplace#suburb-map"
              className="inline-flex items-center min-h-[40px] rounded-full liquid-glass-pill px-4 py-1.5 text-[13px] font-semibold text-white hover:bg-white/25"
            >
              Live map
            </Link>
            <Link
              href="/"
              className="inline-flex items-center min-h-[40px] rounded-full liquid-glass-pill px-4 py-1.5 text-[13px] font-semibold text-white hover:bg-white/25"
            >
              Back to home
            </Link>
          </div>
        </div>

        <div className="rounded-[28px] liquid-glass p-6 mb-6">
          <h1 className="text-3xl font-display font-extrabold text-white glass-text-shadow mb-3">Brisbane suburbs</h1>
          <p className="text-[14px] text-white/90 leading-relaxed mb-4">
            Scan in any Brisbane suburb and tap Request Pickup whenever your bags are full — no weekly bin schedule. Nearby opted-in homes within 3 km pool across suburb borders for a local Runner. Inner south is first because the depots are right beside Moorooka, Annerley, and Tarragindi.{" "}
            <Link href="/guides/containers-for-change-brisbane" className="text-white underline decoration-emerald-300 decoration-2 font-bold hover:text-emerald-200">
              How this fits Containers for Change.
            </Link>
          </p>
          <Link
            href="/runner/signup"
            className="inline-flex items-center min-h-[40px] rounded-full bg-emerald-400 hover:bg-emerald-300 text-slate-950 font-extrabold px-4 py-1.5 text-[13px] transition-colors"
          >
            Drive on demand as a Brisbane Runner →
          </Link>
        </div>

        <div className="rounded-[24px] liquid-glass-light p-5 sm:p-6 mb-7 text-slate-900">
          <SuburbFinder />
          <DensityBoard />
        </div>

        <h2 className="text-[12px] uppercase tracking-wider text-white/95 glass-text-shadow font-bold mb-3">Inner south first</h2>
        <ul className="grid grid-cols-2 sm:grid-cols-3 gap-2.5 mb-8">
          {wedge.map((s) => (
            <li key={s.slug}>
              <Link
                href={`/brisbane/${s.slug}`}
                className="block rounded-2xl liquid-glass-light px-3.5 py-3 text-[14px] font-bold text-slate-900 hover:bg-white transition-colors"
              >
                {s.name}
              </Link>
            </li>
          ))}
        </ul>

        <h2 className="text-[12px] uppercase tracking-wider text-white/95 glass-text-shadow font-bold mb-3">Also signing up</h2>
        <ul className="grid grid-cols-2 sm:grid-cols-3 gap-2.5 mb-8">
          {rest.map((s) => (
            <li key={s.slug}>
              <Link
                href={`/brisbane/${s.slug}`}
                className="block rounded-2xl liquid-glass-light px-3.5 py-3 text-[14px] font-semibold text-slate-900 hover:bg-white transition-colors"
              >
                {s.name}
              </Link>
            </li>
          ))}
        </ul>

        <Link
          href="/"
          className="inline-flex items-center min-h-[44px] rounded-full liquid-glass-pill px-4 py-2 text-[13px] text-white font-semibold hover:bg-white/25"
        >
          Back to home
        </Link>
      </div>
    </div>
  );
}
