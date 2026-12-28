/**
 * Shared full-bleed sunlit Brisbane veranda backdrop for Apple iOS 26 Liquid Glass screens.
 * Bright daylight calibration keeps timber, palms, sky and pool glowing through refractive
 * glass cards while maintaining crisp WCAG legibility for white typography.
 */
export function GlassBackdrop({ printHidden = false }: { printHidden?: boolean }) {
  return (
    <div
      className={`${printHidden ? "print:hidden " : ""}fixed inset-0 z-0 pointer-events-none select-none overflow-hidden`}
      aria-hidden="true"
    >
      {/* eslint-disable-next-line @next/next/no-img-element */}
      <img
        src="/images/brisbane-veranda-glass.webp"
        alt=""
        className="h-full w-full object-cover object-center scale-[1.03] brightness-[1.04] saturate-[1.08]"
      />
      <div
        className="absolute inset-0"
        style={{
          background:
            "linear-gradient(180deg, rgba(8,22,32,0.24) 0%, rgba(10,26,34,0.22) 45%, rgba(6,18,22,0.44) 100%)",
        }}
      />
    </div>
  );
}
