import Link from "next/link";
import { ArrowLeft } from "lucide-react";

export default function NotFound() {
  return (
    <div className="shell not-found-page">
      <span>404 · вне книги заявок</span>
      <h1>Такого рынка пока нет.</h1>
      <p>Возможно, он уже завершился или ссылка была обновлена.</p>
      <Link className="button button-primary" href="/"><ArrowLeft size={18} /> Вернуться к рынкам</Link>
    </div>
  );
}
