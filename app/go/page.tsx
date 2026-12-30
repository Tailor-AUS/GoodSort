"use client";

import { useEffect } from "react";
import Link from "next/link";
import { Building2, Car, ChevronRight, MapPin, ScanBarcode } from "lucide-react";
import { persistWaitlistFromUrl } from "@/lib/config";
import { trackCampaignLanding } from "@/lib/analytics";
import { GlassBackdrop } from "@/app/components/shared/glass-backdrop";
import { InAppBrowserBanner } from "@/app/components/shared/in-app-browser-banner";
import { Logo } from "@/app/components/shared/logo";

export default function GoHubPage() {
  useEffect(() => {
    persistWaitlistFromUrl();
    trackCampaignLanding();
  }, []);

  return (
    <main className="relative min-h-dvh overflow-x-clip flex flex-col items-center justify-center px-5 py-8 text-white">
      <GlassBackdrop />
      <div className="relative z-10 w-full max-w-sm space-y-4">
        <InAppBrowserBanner mode="hub" />

        <div className="text-center pt-1 pb-1">
          <div className="flex justify-center mb-3">
            <Logo size="md" dark />
          </div>
          <h1 className="text-2xl font-display font-extrabold text-white glass-text-shadow">
            Brisbane · 10¢ at your door
          </h1>
          <p className="text-[13px] text-white/90 mt-1 glass-text-shadow">
            Opt in when your bags are full — no weekly bin schedule.
          </p>
        </div>

        <div className="space-y-2.5">
          <Link
            href="/scan"
            className="w-full min-h-[60px] rounded-full liquid-glass-bright pl-5 pr-2 py-2 flex items-center justify-between gap-3 active:scale-[0.99] transition-transform"
          >
            <div className="min-w-0">
              <p className="text-[15px] font-display font-extrabold text-slate-950 truncate">
                Scan a container · earn 10¢
              </p>
              <p className="text-[12px] font-medium text-slate-700 truncate">
                Cans, bottles &amp; QLD wine/spirit glass
              </p>
            </div>
            <span className="h-11 w-11 shrink-0 rounded-full bg-gradient-to-b from-emerald-500 to-emerald-600 text-white flex items-center justify-center shadow-lg">
              <ScanBarcode className="w-5 h-5" />
            </span>
          </Link>

          <Link
            href="/marketplace#suburb-map"
            className="w-full min-h-[56px] rounded-2xl liquid-glass px-4 py-3 flex items-center justify-between gap-3 hover:bg-white/20 active:scale-[0.99] transition-all"
          >
            <div className="flex items-center gap-3 min-w-0">
              <MapPin className="w-5 h-5 text-emerald-300 shrink-0" />
              <div className="min-w-0">
                <p className="text-[14px] font-bold text-white truncate">Check live Brisbane suburbs</p>
                <p className="text-[11px] text-white/80 truncate">3 km on-demand pickup pools</p>
              </div>
            </div>
            <ChevronRight className="w-4 h-4 text-white/75 shrink-0" />
          </Link>

          <Link
            href="/runner/signup"
            className="w-full min-h-[56px] rounded-2xl liquid-glass px-4 py-3 flex items-center justify-between gap-3 hover:bg-white/20 active:scale-[0.99] transition-all"
          >
            <div className="flex items-center gap-3 min-w-0">
              <Car className="w-5 h-5 text-amber-200 shrink-0" />
              <div className="min-w-0">
                <p className="text-[14px] font-bold text-white truncate">Drive as a local Runner ($20 min run)</p>
                <p className="text-[11px] text-white/80 truncate">2¢–4¢/can · claim runs when free</p>
              </div>
            </div>
            <ChevronRight className="w-4 h-4 text-white/75 shrink-0" />
          </Link>

          <Link
            href="/onboard"
            className="w-full min-h-[56px] rounded-2xl liquid-glass px-4 py-3 flex items-center justify-between gap-3 hover:bg-white/20 active:scale-[0.99] transition-all"
          >
            <div className="flex items-center gap-3 min-w-0">
              <Building2 className="w-5 h-5 text-white shrink-0" />
              <div className="min-w-0">
                <p className="text-[14px] font-bold text-white truncate">Apartment &amp; unit syndicates</p>
                <p className="text-[11px] text-white/80 truncate">Keep your own 10¢/can anonymously</p>
              </div>
            </div>
            <ChevronRight className="w-4 h-4 text-white/75 shrink-0" />
          </Link>
        </div>

        <div className="flex items-center justify-center gap-2 flex-wrap pt-1">
          <Link href="/bags" className="min-h-[38px] px-3.5 py-1.5 rounded-full liquid-glass-pill text-[12px] font-semibold text-white hover:bg-white/25 inline-flex items-center">
            Home Bags
          </Link>
          <Link href="/flyer" className="min-h-[38px] px-3.5 py-1.5 rounded-full liquid-glass-pill text-[12px] font-semibold text-white hover:bg-white/25 inline-flex items-center">
            Street Flyer
          </Link>
          <Link href="/guides/containers-for-change-brisbane" className="min-h-[38px] px-3.5 py-1.5 rounded-full liquid-glass-pill text-[12px] font-semibold text-white hover:bg-white/25 inline-flex items-center">
            Brisbane Guide
          </Link>
        </div>

        <p className="text-[11px] text-white/80 text-center leading-relaxed glass-text-shadow pt-2">
          10¢ private sorting credit paid after pickup &amp; depot verification · Tailor Intelligence Pty Ltd (ABN 13 688 827 572).{" "}
          <Link href="/terms" className="underline text-white">Terms</Link>
          {" · "}
          <Link href="/privacy" className="underline text-white">Privacy</Link>
        </p>
      </div>
    </main>
  );
}
