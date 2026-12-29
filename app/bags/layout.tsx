import type { Metadata } from "next";
import { GO_SOCIAL_IMAGE, SITE_NAME } from "@/app/seo";

export const metadata: Metadata = {
  title: "Home Bag Tags",
  description:
    "Tag your 4 sorted home recycling bags (ALU, CLR, COL, GLS) with printable QR codes for on-demand Brisbane kerb pickup.",
  alternates: { canonical: "/bags" },
  openGraph: {
    title: "Home Bag Tags | The Good Sort",
    description:
      "Sort into 4 home bags and print or hand-write your GSB tag for kerb pickup in Brisbane.",
    url: "/bags",
    siteName: SITE_NAME,
    locale: "en_AU",
    type: "website",
    images: [GO_SOCIAL_IMAGE],
  },
  twitter: {
    card: "summary_large_image",
    title: "Home Bag Tags | The Good Sort",
    description:
      "Sort into 4 home bags and print or hand-write your GSB tag for kerb pickup in Brisbane.",
    images: [GO_SOCIAL_IMAGE],
  },
};

export default function BagsLayout({ children }: { children: React.ReactNode }) {
  return children;
}
