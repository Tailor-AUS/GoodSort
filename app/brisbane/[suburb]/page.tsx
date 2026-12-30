import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { BRISBANE_SUBURBS } from "@/lib/brisbane";
import { MarketingHome } from "@/app/components/marketing/marketing-home";
import { SITE_URL, SOCIAL_IMAGE } from "@/app/seo";

export function generateStaticParams() {
  return BRISBANE_SUBURBS.map((s) => ({ suburb: s.slug }));
}

export async function generateMetadata({
  params,
}: {
  params: Promise<{ suburb: string }>;
}): Promise<Metadata> {
  const { suburb } = await params;
  const found = BRISBANE_SUBURBS.find((s) => s.slug === suburb);
  if (!found) return { title: "Brisbane" };
  const description = `Scan eligible containers in ${found.name}. Earn 10¢ each. Opt in when your bags are full — nearby homes within 3 km pool automatically for a local Runner.`;
  return {
    title: `${found.name} — start scanning`,
    description,
    alternates: { canonical: `/brisbane/${found.slug}` },
    openGraph: {
      title: `${found.name} | The Good Sort`,
      description,
      url: `/brisbane/${found.slug}`,
      siteName: "The Good Sort",
      locale: "en_AU",
      type: "website",
      images: [SOCIAL_IMAGE],
    },
    twitter: {
      card: "summary_large_image",
      title: `${found.name} | The Good Sort`,
      description,
      images: [SOCIAL_IMAGE],
    },
  };
}

export default async function SuburbPage({
  params,
}: {
  params: Promise<{ suburb: string }>;
}) {
  const { suburb } = await params;
  const found = BRISBANE_SUBURBS.find((s) => s.slug === suburb);
  if (!found) notFound();
  const structuredData = {
    "@context": "https://schema.org",
    "@type": "Service",
    name: `The Good Sort — ${found.name}`,
    url: `${SITE_URL}/brisbane/${found.slug}`,
    areaServed: {
      "@type": "Place",
      name: `${found.name}, Brisbane, Queensland`,
    },
    provider: {
      "@type": "Organization",
      name: "The Good Sort",
      url: SITE_URL,
    },
    description: `Scan and sort in ${found.name}. Opt in when your bags are full — nearby homes within 3 km pool automatically for a local Runner.`,
  };
  return (
    <>
      <script
        type="application/ld+json"
        dangerouslySetInnerHTML={{ __html: JSON.stringify(structuredData) }}
      />
      <MarketingHome suburbName={found.name} />
    </>
  );
}
