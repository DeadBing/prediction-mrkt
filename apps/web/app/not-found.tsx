import Link from "next/link";
import { ArrowLeft } from "lucide-react";
import { pick } from "@/lib/locale";
import { getServerLocale } from "@/lib/server-locale";

export default async function NotFound() {
  const locale = await getServerLocale();
  return (
    <div className="shell not-found-page">
      <span>{pick(locale, "404 · страница не найдена", "404 · page not found")}</span>
      <h1>{pick(locale, "Такой страницы нет.", "This page does not exist.")}</h1>
      <p>{pick(locale, "Проверьте адрес: возможно, ссылка устарела или страница была перемещена.", "Check the address: the link may be out of date, or the page may have moved.")}</p>
      <Link className="button button-primary" href="/"><ArrowLeft size={18} /> {pick(locale, "Вернуться на главную", "Back to home")}</Link>
    </div>
  );
}
