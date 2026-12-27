// Pure unit-economics and courier/Uber Direct dispatch manifest helpers
// for The Good Sort Brisbane kerbside pickup runs.

export interface RunEconomicsInput {
  containers: number;
  courierDollars: number;
  sorterCents?: number;
  coexRefundCents?: number;
  coexGrossCents?: number;
  cansPerBag?: number;
}

export interface RunEconomics {
  containers: number;
  courierDollars: number;
  estimatedBags: number;
  preCrpMarginPerCanCents: number;
  crpMarginPerCanCents: number;
  preCrpGrossDollars: number;
  crpGrossDollars: number;
  preCrpNetDollars: number;
  crpNetDollars: number;
  preCrpBreakEvenContainers: number | null;
  crpBreakEvenContainers: number | null;
}

export function computeRunEconomics(input: RunEconomicsInput): RunEconomics {
  const containers = Number.isFinite(input.containers) ? Math.max(0, Math.floor(input.containers)) : 0;
  const courierDollars = Number.isFinite(input.courierDollars) ? Math.max(0, input.courierDollars) : 0;
  const sorterCents = Number.isFinite(input.sorterCents) ? Math.max(0, input.sorterCents!) : 8;
  const coexRefundCents = Number.isFinite(input.coexRefundCents) ? Math.max(0, input.coexRefundCents!) : 10;
  const coexGrossCents = Number.isFinite(input.coexGrossCents) ? Math.max(0, input.coexGrossCents!) : 18.04;
  const cansPerBag = Number.isFinite(input.cansPerBag) && input.cansPerBag! > 0 ? input.cansPerBag! : 125;

  const estimatedBags = containers > 0 ? Math.ceil(containers / cansPerBag) : 0;
  const preCrpMarginPerCanCents = Number((coexRefundCents - sorterCents).toFixed(2));
  const crpMarginPerCanCents = Number((coexGrossCents - sorterCents).toFixed(2));

  const preCrpGrossDollars = Number(((containers * preCrpMarginPerCanCents) / 100).toFixed(2));
  const crpGrossDollars = Number(((containers * crpMarginPerCanCents) / 100).toFixed(2));
  const preCrpNetDollars = Number((preCrpGrossDollars - courierDollars).toFixed(2));
  const crpNetDollars = Number((crpGrossDollars - courierDollars).toFixed(2));

  const preCrpBreakEvenContainers =
    preCrpMarginPerCanCents > 0 ? Math.ceil((courierDollars * 100) / preCrpMarginPerCanCents) : null;
  const crpBreakEvenContainers =
    crpMarginPerCanCents > 0 ? Math.ceil((courierDollars * 100) / crpMarginPerCanCents) : null;

  return {
    containers,
    courierDollars,
    estimatedBags,
    preCrpMarginPerCanCents,
    crpMarginPerCanCents,
    preCrpGrossDollars,
    crpGrossDollars,
    preCrpNetDollars,
    crpNetDollars,
    preCrpBreakEvenContainers,
    crpBreakEvenContainers,
  };
}

export interface DispatchManifestStop {
  sequence: number;
  householdName: string;
  address: string;
  suburb?: string | null;
  estimatedContainers: number;
  binIsOut?: boolean;
}

export interface DispatchManifestRun {
  areaName: string;
  estimatedContainers: number;
  estimatedPayoutCents?: number;
  perContainerCents: number;
  dropPointName?: string | null;
  dropPointAddress?: string | null;
  stopDetails?: DispatchManifestStop[];
}

export function buildCourierManifest(run: DispatchManifestRun): string {
  const containers = Math.max(0, Math.floor(run.estimatedContainers || 0));
  const bags = containers > 0 ? Math.ceil(containers / 125) : 0;
  const payoutCents = run.estimatedPayoutCents ?? run.perContainerCents * containers;
  const lines: string[] = [
    `THE GOOD SORT — PICKUP MANIFEST (${run.areaName})`,
    `Volume: ~${containers.toLocaleString()} containers (~${bags} bag${bags === 1 ? "" : "s"}) | Est. driver payout: $${(payoutCents / 100).toFixed(2)}`,
    "",
    "Pickup stops:",
  ];

  const stops = run.stopDetails ?? [];
  if (stops.length === 0) {
    lines.push("  (No stop addresses attached yet — check Households list)");
  } else {
    for (const s of stops) {
      const stopBags = s.estimatedContainers > 0 ? Math.ceil(s.estimatedContainers / 125) : 1;
      const kerbFlag = s.binIsOut ? " [bags on kerb]" : " [at home]";
      lines.push(
        `  ${s.sequence}. ${s.householdName} — ${s.address} (~${s.estimatedContainers} cans, ~${stopBags} bag${stopBags === 1 ? "" : "s"})${kerbFlag}`,
      );
    }
  }

  lines.push("");
  const dropLine = run.dropPointName
    ? `${run.dropPointName}${run.dropPointAddress ? ` — ${run.dropPointAddress}` : ""}`
    : "RECAN Yeerongpilly (Containers for Change) — 993 Fairfield Rd, Yeerongpilly QLD 4105";
  lines.push(`Drop-off depot: ${dropLine}`);
  lines.push("Streams: Blue (ALU) · Teal (CLR) · Amber (COL) · Green (GLS)");

  return lines.join("\n");
}
