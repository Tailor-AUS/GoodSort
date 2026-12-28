"use client";

import { useEffect, useState } from "react";
import { LIVE_VOLUME_THRESHOLD, inviteMessage, streetInviteUrl, titleSuburb, canonicalSuburb } from "@/lib/brisbane";
import { readStoredProfileId } from "@/lib/config";
import { InviteActions } from "@/app/components/shared/invite-actions";

type WaitlistCardProps = {
  suburb?: string | null;
  households: number;
  needed: number;
  live: boolean;
  binStatus?: string | null;
  dayName?: string | null;
  day?: number | null;
  building?: boolean;
  hideInvite?: boolean;
  containers?: number;
};

export function WaitlistCard({ suburb, households, needed, live, binStatus, dayName, day, building, hideInvite, containers }: WaitlistCardProps) {
  const place = suburb ? titleSuburb(suburb) : "your suburb";
  const ordered = binStatus === "allocated";
  const arriving = binStatus === "delivered" || binStatus === "collecting";
  const [profileId, setProfileId] = useState<string | undefined>(undefined);
  useEffect(() => { setProfileId(readStoredProfileId()); }, []);
  const inviteUrl = streetInviteUrl({ suburb, day, dayName, profileId });
  const volume = containers ?? 0;
  const message = inviteMessage(inviteUrl, suburb, { dayName, containers: volume, households, needed, live });

  // No usable suburb means the server is not counting this member at all.
  // Saying "0/1000 containers in your suburb" reads as on-track and is not
  // true — there is no suburb, so nothing is accruing anywhere.
  const noSuburb = !building && canonicalSuburb(suburb) === null;

  let title = building ? `Building list in ${place}` : `Keep scanning in ${place}`;
  let body = building
    ? `${volume.toLocaleString()} container${volume === 1 ? "" : "s"} scanned on the street so far. Invite nearby homes to scan and opt in.`
    : `${volume.toLocaleString()} container${volume === 1 ? "" : "s"} scanned in ${place}. Tap Request Pickup when your bags are full — nearby opted-in homes within 3 km pool automatically for a local Runner.`;
  if (noSuburb) {
    title = "We do not know your suburb yet";
    body = "Your scans are safe, but they cannot join a 3 km pickup pool until we know where to collect. Add your suburb to get started.";
  } else if (arriving) {
    title = `${place} is collecting`;
    body = "Bag out your sorted containers when we collect. We take them to a refund point or depot.";
  } else if (ordered) {
    title = `${place} pickup run is active`;
    body = "We'll tell you when to put your tagged bags on the kerb. Invite neighbours so more local runs stay fast.";
  } else if (live) {
    title = building ? `${place} · Runner runs active nearby` : `${place} · ready for on-demand pickup`;
    body = building
      ? "Common-area pickups are phase 2 — invite nearby houses to scan and pool kerb pickups."
      : "Nearby homes can pool together right now. Tap Request Pickup whenever your tagged bags are ready.";
  }

  return (
    <div className="rounded-[24px] liquid-glass px-4 py-4 mb-3 text-white">
      <div className="flex items-center justify-between gap-2 mb-1">
        <p className="text-[11px] uppercase tracking-wider text-emerald-200 font-bold">3 km Pool</p>
        {!noSuburb && (
          <span className="rounded-full bg-white/15 border border-white/25 px-2.5 py-0.5 text-[11px] font-bold text-white tabular-nums">
            {live ? "Ready" : `${volume.toLocaleString()} scanned`}
          </span>
        )}
      </div>
      <p className="text-[16px] font-display font-extrabold text-white glass-text-shadow">{title}</p>
      <p className="text-[12px] text-white/85 leading-relaxed mt-1">{body}</p>
      {noSuburb && (
        <a href="/onboard" className="mt-2.5 inline-block text-[12px] font-bold text-emerald-200 hover:text-white underline">
          Add your suburb →
        </a>
      )}
      {/* With no suburb, streetInvitePath falls back to "/" — so sharing here
          would send the bare city-wide link that 2a8ea09 removed. */}
      {!arriving && !hideInvite && !noSuburb && (
        <div className="mt-3.5">
          <InviteActions url={inviteUrl} message={message} compact />
        </div>
      )}
    </div>
  );
}
