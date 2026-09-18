import type { Metadata } from "next";
import { WhiteLabelConstructor } from "@/components/white-label-constructor";
import { brandName } from "@/lib/brand";
import { pick } from "@/lib/locale";
import { getServerLocale } from "@/lib/server-locale";

export async function generateMetadata(): Promise<Metadata> {
  const locale = await getServerLocale();
  return {
    title: pick(locale, "Конструктор бренда", "Brand constructor"),
    description: pick(locale,
      `Соберите свой white label на платформе ${brandName}: цвета кнопок и фона, логотип и данные бренда с предпросмотром в реальном времени.`,
      `Build your white label on ${brandName}: button and background colours, a logo, and brand details with a live preview.`),
    robots: { index: false, follow: false },
  };
}

export default function WhiteLabelConstructorPage() {
  return <WhiteLabelConstructor />;
}
