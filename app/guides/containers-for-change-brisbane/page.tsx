import type { Metadata } from "next";
import Link from "next/link";
import { LIVE_VOLUME_THRESHOLD, wedgeSuburbs } from "@/lib/brisbane";
import { Logo } from "@/app/components/shared/logo";
import { GlassBackdrop } from "@/app/components/shared/glass-backdrop";
import { SITE_URL, SOCIAL_IMAGE } from "@/app/seo";

const PATH = "/guides/containers-for-change-brisbane";
const TITLE = "Containers for Change in Brisbane";
const DESCRIPTION =
  "Eligible drink containers in Queensland are worth 10¢ at a refund point. Scan them at home with The Good Sort for an 8¢ sorting credit, then opt in whenever your bags are full — nearby homes within 3 km pool automatically for a local Runner.";

export const metadata: Metadata = {
  title: TITLE,
  description: DESCRIPTION,
  alternates: { canonical: PATH },
  openGraph: {
    title: `${TITLE} | The Good Sort`,
    description: DESCRIPTION,
    url: PATH,
    siteName: "The Good Sort",
    locale: "en_AU",
    type: "article",
    images: [SOCIAL_IMAGE],
  },
  twitter: {
    card: "summary_large_image",
    title: `${TITLE} | The Good Sort`,
    description: DESCRIPTION,
    images: [SOCIAL_IMAGE],
  },
};

const faq = [
  {
    q: "Is The Good Sort the 10¢ Containers for Change refund?",
    a: "No. The scheme pays 10¢ when an eligible container is presented at a refund point. The Good Sort pays an 8¢ sorting credit after pickup and depot verification. We are not a Containers for Change refund point.",
  },
  {
    q: "Can I start if nobody else in my suburb has scanned yet?",
    a: "Yes. Scanning is open across Brisbane City Council suburbs today. Tap Request Pickup whenever your bags are full — opted-in homes within 3 km pool automatically across suburb borders once the combined run crosses the $20 Runner minimum. City-wide totals never unlock a trip.",
  },
  {
    q: "Do I have to drive to a depot?",
    a: "No. You scan containers at home, sort them into your own bags, and tap Request Pickup whenever your bags are full — no weekly bin schedule. Once nearby opted-in homes within 3 km form a run, a local Runner collects your tagged bags from the kerb.",
  },
  {
    q: "Why do I scan containers at home instead of dropping off an unsorted bag?",
    a: "Scanning does two things: it builds the 3 km local pickup pool that dispatches a Runner when homes opt in, and it tracks your individual 8¢ household sorting credit against your tagged bags before depot verification.",
  },
  {
    q: "How is The Good Sort different from a body-corporate or apartment bin-room bag collection?",
    a: "With most building bag collections, the 10¢ refund goes to the body corporate fund rather than the resident who bought the drinks. With The Good Sort, residents keep their own 8¢/container — either individually or by pooling kerb pickups with neighbours through an anonymous Building Syndicate (your name and unit number stay private).",
  },
];

export default function ContainersForChangeBrisbanePage() {
  const wedge = wedgeSuburbs();
  const structuredData = {
    "@context": "https://schema.org",
    "@type": "FAQPage",
    mainEntity: faq.map((item) => ({
      "@type": "Question",
      name: item.q,
      acceptedAnswer: { "@type": "Answer", text: item.a },
    })),
  };

  return (
    <div className="relative min-h-dvh overflow-x-clip px-4 sm:px-6 py-8 sm:py-10">
      <GlassBackdrop />
      <div className="relative z-10 max-w-2xl mx-auto">
        <script
          type="application/ld+json"
          dangerouslySetInnerHTML={{ __html: JSON.stringify(structuredData) }}
        />
        <div className="flex items-center justify-between mb-6">
          <Logo size="sm" dark />
          <Link
            href="/"
            className="inline-flex items-center min-h-[40px] rounded-full liquid-glass-pill px-4 py-1.5 text-[13px] font-semibold text-white hover:bg-white/25"
          >
            Back to home
          </Link>
        </div>
        <div className="rounded-[28px] liquid-glass-light p-6 sm:p-10 text-slate-900">
      <p className="text-[12px] font-semibold uppercase tracking-[0.15em] text-violet-800 mb-3">
        Brisbane · scan first
      </p>
      <h1 className="text-3xl sm:text-4xl font-display font-extrabold text-slate-950 leading-tight mb-4">
        Containers for Change in Brisbane, without the depot queue
      </h1>
      <p className="text-[16px] text-slate-700 leading-relaxed mb-4">
        About a third of eligible drink containers in Queensland never reach a refund point.
        The 10¢ is real. The Saturday queue is why it goes unclaimed.
      </p>
      <p className="text-[16px] text-slate-700 leading-relaxed mb-8">
        The Good Sort is the at-home, on-demand version. Scan a container, earn an 8¢ sorting
        credit, sort into your own bags, and tap Request Pickup whenever you&apos;re ready —
        no weekly bin schedule. Nearby opted-in homes within 3 km pool automatically for a
        local Runner (about {LIVE_VOLUME_THRESHOLD.toLocaleString()} cans fills a full run).
      </p>

      <Link
        href="/scan"
        className="inline-flex items-center justify-center bg-gradient-to-b from-green-500 to-green-600 text-white font-extrabold px-5 py-4 rounded-2xl text-[16px] min-h-[52px]"
      >
        Scan a container
      </Link>

      <h2 className="text-xl font-display font-extrabold text-slate-900 mt-12 mb-3">
        What the 10¢ actually is
      </h2>
      <p className="text-[15px] text-slate-600 leading-relaxed mb-4">
        Queensland&apos;s container refund scheme pays 10¢ for most drink
        containers between 150ml and 3L when they are presented at a refund
        point: a depot, a reverse vending machine, or a bag drop. Wine and
        spirit bottles in that size range have been in the scheme since
        November 2023.
      </p>
      <p className="text-[15px] text-slate-600 leading-relaxed">
        That scheme refund is paid at an approved refund point when containers
        are presented. Your 8¢ on The Good Sort is a private sorting credit —
        pending until a volume run is collected and the containers are verified
        at the depot. This site is not an approved refund point.
      </p>

      <h2 className="text-xl font-display font-extrabold text-slate-900 mt-12 mb-3">
        What you can do today
      </h2>
      <ol className="list-decimal pl-5 text-[15px] text-slate-600 space-y-3">
        <li>Open the scanner and photograph or barcode-scan one eligible can, bottle, popper, or QLD wine/spirit glass bottle.</li>
        <li>Confirm the material. An eligible container credits 8¢, pending.</li>
        <li>Add your email and Brisbane address so your scans count toward a suburb run (PayID or bank details can be added anytime before $20 cleared).</li>
        <li>Sort into four household bags at home: <strong>Aluminium cans (ALU)</strong>, <strong>Clear plastic bottles (CLR)</strong>, <strong>Coloured plastic &amp; poppers (COL)</strong>, and <strong>Glass bottles (GLS)</strong>.</li>
      </ol>
      <p className="text-[15px] text-slate-600 leading-relaxed mt-4">
        Use any sturdy household bags you already have — you do not wait for a wheelie bin to be delivered, and you do not need neighbours signed up before your first scan. Live in an apartment? Join with your unit address to connect with an anonymous Building Syndicate so residents keep their own 8¢/can instead of donating it to body corporate.
      </p>

      <h2 className="text-xl font-display font-extrabold text-slate-900 mt-12 mb-3">
        When a Runner actually comes
      </h2>
      <p className="text-[15px] text-slate-600 leading-relaxed mb-4">
        There is no fixed weekly bin night. Tap Request Pickup in the app whenever your
        sorted bags are full. Opted-in homes within 3 km pool across suburb borders and
        auto-dispatch to local Runners as soon as combined payout crosses the $20 minimum
        (with about {LIVE_VOLUME_THRESHOLD.toLocaleString()} containers forming a full
        suburb run). Until a Runner claims your run, keep your bags indoors. City-wide
        totals never unlock a run.
      </p>
      <p className="text-[15px] text-slate-600 leading-relaxed">
        Inner south is first: Moorooka, Annerley, and Tarragindi (4103/4105/4121) —
        right beside the Yeerongpilly, Fairfield, and Salisbury refund points.
        Anyone in a Brisbane City Council suburb can still scan today.
      </p>

      <h2 className="text-xl font-display font-extrabold text-slate-900 mt-12 mb-4">
        Start in your suburb
      </h2>
      <ul className="grid grid-cols-2 gap-2 mb-8">
        {wedge.map((s) => (
          <li key={s.slug}>
            <Link
              href={`/brisbane/${s.slug}`}
              className="block border border-slate-200 rounded-xl px-3 py-3 text-[14px] font-semibold text-slate-900 hover:border-green-500"
            >
              {s.name}
            </Link>
          </li>
        ))}
      </ul>
      <div className="flex flex-wrap items-center gap-4">
        <Link href="/brisbane" className="text-[13px] text-green-700 font-semibold">
          Every Brisbane suburb →
        </Link>
        <Link href="/runner/signup" className="text-[13px] text-slate-700 font-semibold hover:text-green-700">
          Drive as a local Runner →
        </Link>
      </div>

      <h2 className="text-xl font-display font-extrabold text-slate-900 mt-12 mb-4">
        Questions
      </h2>
      <div className="space-y-6">
        {faq.map((item) => (
          <div key={item.q}>
            <h3 className="text-[15px] font-bold text-slate-900 mb-1">{item.q}</h3>
            <p className="text-[14px] text-slate-600 leading-relaxed">{item.a}</p>
          </div>
        ))}
      </div>

      <div className="mt-12 mb-8">
        <Link
          href="/scan"
          className="inline-flex items-center justify-center bg-gradient-to-b from-green-500 to-green-600 text-white font-extrabold px-5 py-4 rounded-2xl text-[16px] min-h-[52px]"
        >
          Scan a container
        </Link>
      </div>

      <p className="text-[12px] text-slate-500 leading-relaxed border-t border-slate-200/70 pt-6">
        Sorting credits are a private reward, not the 10¢ Containers for Change
        refund. We are not claiming approval as a refund point.{" "}
        <Link href="/terms" className="underline">Terms</Link>
        {" · "}
        <Link href="/privacy" className="underline">Privacy</Link>
        {" · "}
        <Link href="/flyer" className="underline">Printable flyer</Link>
        {" · "}
        <Link href="/" className="underline">Home</Link>
        {" · "}
        <a href={SITE_URL} className="underline">thegoodsort.org</a>
      </p>
        </div>
      </div>
    </div>
  );
}
