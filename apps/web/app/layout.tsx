import type { Metadata } from "next";
import { SiteFooter } from "@/components/site-footer";
import { SiteHeader } from "@/components/site-header";
import "./globals.css";

export const metadata: Metadata = {
  metadataBase: new URL(process.env.NEXT_PUBLIC_SITE_URL ?? "http://localhost:8080"),
  title: {
    default: "Qanta — часовой рынок прогнозов",
    template: "%s · Qanta",
  },
  description: "Qanta — часовые рынки BTC/USDT и ETH/USDT на виртуальный баланс VUSD без денежной стоимости.",
  openGraph: {
    type: "website",
    locale: "ru_RU",
    siteName: "Qanta",
    title: "Qanta — часовой рынок прогнозов",
    description: "BTC/USDT и ETH/USDT на один час. Открытая книга заявок и подтверждение результата по Binance Spot.",
    images: [{
      url: "/qanta-social-preview.png",
      width: 1200,
      height: 630,
      alt: "Qanta — часовой рынок прогнозов",
    }],
  },
  twitter: {
    card: "summary_large_image",
    title: "Qanta — часовой рынок прогнозов",
    description: "BTC/USDT и ETH/USDT на один час. VUSD не имеет денежной стоимости.",
    images: ["/qanta-social-preview.png"],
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
