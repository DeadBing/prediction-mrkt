import { SiteLink as Link } from "@/components/site-link";
import { BrandLogo, BrandWord } from "@/components/brand-logo";
import type { BrandChrome } from "@/lib/white-label-chrome";
import { brandName } from "@/lib/brand";
import { pick } from "@/lib/locale";
import { getServerLocale } from "@/lib/server-locale";

export async function SiteFooter({ brand = null }: { brand?: BrandChrome | null } = {}) {
  const locale = await getServerLocale();
  const siteName = brand?.name ?? brandName;
  return (
    <footer className="site-footer">
      <div className="shell footer-grid">
        <div>
          <Link href={brand?.homeHref ?? "/"} className="brand footer-brand" aria-label={pick(locale, `${siteName} — на главную`, `${siteName} — home`)}>
            <BrandLogo brand={brand} size={28} />
            {brand ? <span className="brand-word">{brand.name}</span> : <BrandWord />}
          </Link>
          <p>{pick(locale, "Автоматические рынки криптовалют, Forex, CFD, экономических релизов и природных событий на виртуальный баланс VUSD.", "Automatic cryptocurrency, Forex, CFD, economic-release, and natural-event markets using a virtual VUSD balance.")}</p>
        </div>
        <nav aria-label={pick(locale, "Ссылки в подвале", "Footer links")}>
          <Link href="/">{pick(locale, "Рынки", "Markets")}</Link>
          <Link href="/leaderboard">{pick(locale, "Рейтинг", "Leaderboard")}</Link>
          {!brand && <>
            <Link href="/about">{pick(locale, "О Premarex", "About Premarex")}</Link>
            <Link href="/how-it-works">{pick(locale, "Как это работает", "How it works")}</Link>
          </>}
          <Link href="/portfolio">{pick(locale, "Портфель", "Portfolio")}</Link>
          <Link href="/register">{pick(locale, "Создать аккаунт", "Create account")}</Link>
        </nav>
        <div className="demo-notice">
          <span className="status-dot" />
          <div>
            <strong>{pick(locale, "Демонстрационная среда", "Demo environment")}</strong>
            <p>{pick(locale, "VUSD · виртуальный баланс · без денежной стоимости. VUSD нельзя купить, вывести, обменять или конвертировать в деньги.", "VUSD · Virtual balance · No cash value. VUSD cannot be bought, withdrawn, exchanged, or converted into money.")}</p>
          </div>
        </div>
      </div>
      <div className="shell footer-bottom">
        <span>© 2026 {siteName}</span>
        <span>{pick(locale, "Закрытый пилот · криптовалюты · Forex · CFD · экономика · природа", "Closed pilot · cryptocurrency · Forex · CFDs · economic releases · natural events")}</span>
      </div>
    </footer>
  );
}
