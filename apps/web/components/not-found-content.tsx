import NextLink from "next/link";
import { SiteLink } from "@/components/site-link";
import { ArrowLeft } from "lucide-react";
import { pick } from "@/lib/locale";
import { getServerLocale } from "@/lib/server-locale";

export async function NotFoundContent({ platform = false }: { platform?: boolean } = {}) {
  const Link = platform ? NextLink : SiteLink;
  const locale = await getServerLocale();
  return (
    <div className="shell not-found-page">
      <span>{pick(locale, "404 · вне книги заявок", "404 · outside the order book")}</span>
      <h1>{pick(locale, "Такого рынка пока нет.", "This market does not exist yet.")}</h1>
      <p>{pick(locale, "Возможно, он уже завершился или ссылка была обновлена.", "It may have ended already, or the link may have changed.")}</p>
      <Link className="button button-primary" href="/"><ArrowLeft size={18} /> {pick(locale, "Вернуться к рынкам", "Back to markets")}</Link>
    </div>
  );
}
