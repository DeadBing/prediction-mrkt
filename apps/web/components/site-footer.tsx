import Link from "next/link";

export function SiteFooter() {
  return (
    <footer className="site-footer">
      <div className="shell footer-grid">
        <div>
          <Link href="/" className="brand footer-brand" aria-label="Пульс — на главную">
            <span className="brand-mark"><span /></span>
            <span className="brand-word">ПУЛЬС</span>
          </Link>
          <p>Рынок прогнозов на виртуальные очки. Здесь идеи встречаются с ценой.</p>
        </div>
        <nav aria-label="Ссылки в подвале">
          <Link href="/">Рынки</Link>
          <Link href="/leaderboard">Рейтинг</Link>
          <Link href="/portfolio">Портфель</Link>
          <Link href="/register">Создать аккаунт</Link>
        </nav>
        <div className="demo-notice">
          <span className="status-dot" />
          <div>
            <strong>Демонстрационная среда</strong>
            <p>Демо-кредиты не имеют денежной ценности. Торговля не является финансовой услугой.</p>
          </div>
        </div>
      </div>
      <div className="shell footer-bottom">
        <span>© 2026 Пульс</span>
        <span>Сделано для тех, кто готов обновлять мнение</span>
      </div>
    </footer>
  );
}
