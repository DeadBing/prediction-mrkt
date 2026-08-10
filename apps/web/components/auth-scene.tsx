import { BarChart3, BookOpenCheck, Layers3, ShieldCheck } from "lucide-react";

export function AuthScene({ register = false }: { register?: boolean }) {
  return (
    <aside className="auth-scene" aria-label="Преимущества Пульса">
      <div className="auth-scene-orbit orbit-one" /><div className="auth-scene-orbit orbit-two" />
      <div className="auth-scene-content">
        <span className="auth-scene-tag"><ShieldCheck size={15} /> виртуальная торговля</span>
        <h2>{register ? "Прогноз — это не угадывание. Это позиция, у которой есть цена." : "Рынок меняется. Хороший прогноз меняется вместе с ним."}</h2>
        <div className="auth-feature-list">
          <div><span><BookOpenCheck size={19} /></span><p><strong>Открытая книга</strong>Видно, как формируется каждая цена.</p></div>
          <div><span><Layers3 size={19} /></span><p><strong>Несколько исходов</strong>Выбирайте точнее, чем просто «да» или «нет».</p></div>
          <div><span><BarChart3 size={19} /></span><p><strong>Честная статистика</strong>В рейтинге только завершённые рынки.</p></div>
        </div>
      </div>
      <div className="auth-quote"><span>42%</span><p>Текущая оценка рынка: OpenAI возглавит AI-рейтинг к концу 2026 года.</p></div>
    </aside>
  );
}
