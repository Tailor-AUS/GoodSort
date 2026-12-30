import type { Metadata } from "next";
import { RUNNER_SOCIAL_IMAGE, SITE_NAME } from "@/app/seo";

export const metadata: Metadata = {
  title: "Drive as a Brisbane Runner",
  description:
    "Claim dense 3 km Brisbane pickup runs whenever you're free. $20 min run · 2¢–4¢/can, separate from the household 10¢ sorting credit.",
  alternates: { canonical: "/runner/signup" },
  openGraph: {
    title: "Drive on demand in Brisbane | The Good Sort",
    description:
      "$20 min run · 2¢–4¢/can · 3 km pickup clusters. No fixed shifts or weekly bin schedules.",
    url: "/runner/signup",
    siteName: SITE_NAME,
    locale: "en_AU",
    type: "website",
    images: [RUNNER_SOCIAL_IMAGE],
  },
  twitter: {
    card: "summary_large_image",
    title: "Drive on demand in Brisbane | The Good Sort",
    description:
      "$20 min run · 2¢–4¢/can · 3 km pickup clusters. No fixed shifts or weekly bin schedules.",
    images: [RUNNER_SOCIAL_IMAGE],
  },
};

export default function RunnerSignupLayout({ children }: { children: React.ReactNode }) {
  return children;
}
