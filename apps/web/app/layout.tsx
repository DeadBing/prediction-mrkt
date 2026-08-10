import type { Metadata } from "next";
import { SiteFooter } from "@/components/site-footer";
import { SiteHeader } from "@/components/site-header";
import "./globals.css";

export const metadata: Metadata = {
  metadataBase: new URL(process.env.NEXT_PUBLIC_SITE_URL ?? "http://localhost:8080"),
  title: {
    default: "Пульс — рынок прогнозов",
    template: "%s · Пульс",
  },
  description: "Пульс — открытый рынок прогнозов на демо-кредиты: технологии, экономика, крипто и спорт.",
  openGraph: {
    type: "website",
    locale: "ru_RU",
    siteName: "Пульс",
    title: "Пульс — рынок прогнозов",
    description: "Торгуйте тем, что будет дальше. Открытая книга прогнозов на демо-кредиты.",
    images: [{
      url: "/social-preview.png",
      width: 1200,
      height: 630,
      alt: "Пульс — рынок прогнозов",
    }],
  },
  twitter: {
    card: "summary_large_image",
    title: "Пульс — рынок прогнозов",
    description: "Торгуйте тем, что будет дальше. Открытая книга прогнозов на демо-кредиты.",
    images: ["/social-preview.png"],
  },
};

export default function RootLayout({ children }: Readonly<{ children: React.ReactNode }>) {
  return (
    <html lang="ru">
      <body>
        <a className="skip-link" href="#main-content">Перейти к содержанию</a>
        <div className="app-frame">
          <SiteHeader />
          <main id="main-content">{children}</main>
          <SiteFooter />
        </div>
      </body>
    </html>
  );
}
