import type { Metadata } from "next";

export const SITE_URL = (
  process.env.NEXT_PUBLIC_SITE_URL || "https://thegoodsort.org"
).replace(/\/+$/, "");

export const SITE_NAME = "The Good Sort";
export const SITE_TITLE = "The Good Sort | Start scanning today in Brisbane";
export const SITE_DESCRIPTION =
  "Scan eligible cans and bottles in Brisbane. Earn 10¢ sorting credit each. Tap Request Pickup when your bags are full — no weekly bin schedule; nearby homes within 3 km pool for a local Runner.";

export const SOCIAL_IMAGE = {
  url: "/images/og-thegoodsort.jpg",
  width: 1200,
  height: 630,
  type: "image/jpeg",
  alt: "The Good Sort — four structured sorting totes in Brisbane for 10¢ container pickup",
};

export const RUNNER_SOCIAL_IMAGE = {
  url: "/images/og-runner-brisbane.png",
  width: 1200,
  height: 630,
  type: "image/png",
  alt: "Drive on demand in Brisbane with The Good Sort — $20 min run, 2¢–4¢/can, 3 km pickup clusters",
};

export const GO_SOCIAL_IMAGE = {
  url: "/images/og-go-hub.png",
  width: 1200,
  height: 630,
  type: "image/png",
  alt: "The Good Sort Brisbane — Scan, sort, skip the depot. 10¢ sorting credit at your door.",
};

export const seoKeywords = [
  "The Good Sort",
  "GoodSort",
  "Brisbane recycling pickup",
  "container refund pickup",
  "Containers for Change",
  "Queensland container refund scheme",
  "cash for cans Brisbane",
  "recycling waitlist Brisbane",
  "recycling app Australia",
];

export const homeMetadata: Metadata = {
  title: SITE_TITLE,
  description: SITE_DESCRIPTION,
  alternates: {
    canonical: "/",
  },
  openGraph: {
    title: SITE_TITLE,
    description: SITE_DESCRIPTION,
    url: "/",
    siteName: SITE_NAME,
    locale: "en_AU",
    type: "website",
    images: [SOCIAL_IMAGE],
  },
  twitter: {
    card: "summary_large_image",
    title: SITE_TITLE,
    description: SITE_DESCRIPTION,
    images: [SOCIAL_IMAGE],
  },
};

export const noIndexMetadata: Metadata = {
  robots: {
    index: false,
    follow: false,
    googleBot: {
      index: false,
      follow: false,
      noimageindex: true,
    },
  },
};

export function absoluteUrl(path = "/") {
  return new URL(path, SITE_URL).toString();
}
