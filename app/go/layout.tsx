import type { Metadata } from "next";
import { GO_SOCIAL_IMAGE, SITE_NAME } from "@/app/seo";

export const metadata: Metadata = {
  title: "Quick Links",
  description:
    "Scan cans & bottles in Brisbane for a 10¢ sorting credit, check live 3 km suburb pools, or drive on demand as a local Runner.",
  alternates: { canonical: "/go" },
  openGraph: {
    title: "The Good Sort | Brisbane Quick Links",
    description:
      "Scan at home for 10¢, opt in when your bags are full, or drive on demand ($20 min run · 2¢–4¢/can).",
    url: "/go",
    siteName: SITE_NAME,
    locale: "en_AU",
    type: "website",
    images: [GO_SOCIAL_IMAGE],
  },
  twitter: {
    card: "summary_large_image",
    title: "The Good Sort | Brisbane Quick Links",
    description:
      "Scan at home for 10¢, opt in when your bags are full, or drive on demand ($20 min run · 2¢–4¢/can).",
    images: [GO_SOCIAL_IMAGE],
  },
};

export default function GoLayout({ children }: { children: React.ReactNode }) {
  return children;
}
