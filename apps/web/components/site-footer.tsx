import Link from "next/link";

export function SiteFooter() {
  return (
    <footer className="site-footer">
      <div className="shell footer-grid">
        <div>
          <Link href="/" className="brand footer-brand" aria-label="Qanta — на главную">
            <span className="brand-mark"><span /></span>
            <span className="brand-word">QANTA</span>
          </Link>
          <p>Часовой рынок прогнозов BTC/USDT и ETH/USDT на виртуальный баланс VUSD.</p>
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
            <p>VUSD · Virtual balance · No cash value. VUSD нельзя купить, вывести, обменять или конвертировать в деньги.</p>
          </div>
        </div>
      </div>
      <div className="shell footer-bottom">
        <span>© 2026 Qanta</span>
        <span>Закрытый пилот · BTC/USDT и ETH/USDT · 1 час</span>
      </div>
    </footer>
  );
}
