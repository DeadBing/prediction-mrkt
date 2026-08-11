import Link from "next/link";
import type { ReactNode } from "react";
import type { Tone } from "@/lib/admin-types";
import { Icon, type IconName } from "./icon";

export function Badge({ children, tone = "neutral", dot = false }: { children: ReactNode; tone?: Tone; dot?: boolean }) {
  return (
    <span className={`badge badge--${tone}`}>
      {dot ? <span className="badge__dot" /> : null}
      {children}
    </span>
  );
}

export function PageHeader({
  eyebrow,
  title,
  description,
  actions,
}: {
  eyebrow?: string;
  title: string;
  description: string;
  actions?: ReactNode;
}) {
  return (
    <header className="page-header">
      <div>
        {eyebrow ? <div className="eyebrow">{eyebrow}</div> : null}
        <h1>{title}</h1>
        <p>{description}</p>
      </div>
      {actions ? <div className="page-header__actions">{actions}</div> : null}
    </header>
  );
}

export function ButtonLink({
  href,
  children,
  icon,
  variant = "primary",
}: {
  href: string;
  children: ReactNode;
  icon?: IconName;
  variant?: "primary" | "secondary" | "ghost" | "danger";
}) {
  return (
    <Link href={href} className={`button button--${variant}`}>
      {icon ? <Icon name={icon} width={17} height={17} /> : null}
      {children}
    </Link>
  );
}

export function SectionHeading({ title, description, action }: { title: string; description?: string; action?: ReactNode }) {
  return (
    <div className="section-heading">
      <div>
        <h2>{title}</h2>
        {description ? <p>{description}</p> : null}
      </div>
      {action}
    </div>
  );
}

export function Sparkline({ points, tone = "info", id, label = "Динамика показателя" }: { points: number[]; tone?: Tone; id: string; label?: string }) {
  const width = 120;
  const height = 38;
  const min = Math.min(...points);
  const max = Math.max(...points);
  const range = Math.max(max - min, 1);
  const coords = points
    .map((point, index) => `${(index / (points.length - 1)) * width},${height - ((point - min) / range) * (height - 5) - 2}`)
    .join(" ");
  const area = `0,${height} ${coords} ${width},${height}`;

  return (
    <svg className={`sparkline sparkline--${tone}`} viewBox={`0 0 ${width} ${height}`} preserveAspectRatio="none" role="img" aria-label={label}>
      <defs>
        <linearGradient id={`spark-${id}`} x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="currentColor" stopOpacity=".22" />
          <stop offset="1" stopColor="currentColor" stopOpacity="0" />
        </linearGradient>
      </defs>
      <polygon points={area} fill={`url(#spark-${id})`} stroke="none" />
      <polyline points={coords} fill="none" vectorEffect="non-scaling-stroke" stroke="currentColor" strokeWidth="1.8" />
    </svg>
  );
}

export function LineChart({
  points,
  id,
  color = "indigo",
  height = 220,
  label = "График динамики",
}: {
  points: number[];
  id: string;
  color?: "indigo" | "green" | "amber";
  height?: number;
  label?: string;
}) {
  const width = 700;
  const padding = 8;
  const min = Math.min(...points);
  const max = Math.max(...points);
  const range = Math.max(max - min, 1);
  const coords = points.map((point, index) => ({
    x: padding + (index / (points.length - 1)) * (width - padding * 2),
    y: height - padding - ((point - min) / range) * (height - padding * 2),
  }));
  const line = coords.map(({ x, y }) => `${x},${y}`).join(" ");
  const area = `${padding},${height} ${line} ${width - padding},${height}`;
  const last = coords.at(-1)!;

  return (
    <svg className={`line-chart line-chart--${color}`} viewBox={`0 0 ${width} ${height}`} preserveAspectRatio="none" role="img" aria-label={label}>
      <defs>
        <linearGradient id={`area-${id}`} x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="currentColor" stopOpacity=".2" />
          <stop offset="1" stopColor="currentColor" stopOpacity="0" />
        </linearGradient>
      </defs>
      {[0.2, 0.4, 0.6, 0.8].map((lineY) => (
        <line key={lineY} x1="0" y1={height * lineY} x2={width} y2={height * lineY} className="chart-grid" vectorEffect="non-scaling-stroke" />
      ))}
      <polygon points={area} fill={`url(#area-${id})`} stroke="none" />
      <polyline points={line} fill="none" stroke="currentColor" strokeWidth="2.5" vectorEffect="non-scaling-stroke" />
      <circle cx={last.x} cy={last.y} r="5" fill="var(--surface)" stroke="currentColor" strokeWidth="3" vectorEffect="non-scaling-stroke" />
    </svg>
  );
}

export function Stat({ label, value, hint, tone }: { label: string; value: string; hint?: string; tone?: Tone }) {
  return (
    <div className={`stat ${tone ? `stat--${tone}` : ""}`}>
      <span>{label}</span>
      <strong>{value}</strong>
      {hint ? <small>{hint}</small> : null}
    </div>
  );
}

export function IconButton({ label, icon }: { label: string; icon: IconName }) {
  return (
    <button className="icon-button" type="button" aria-label={label} title={label}>
      <Icon name={icon} width={18} height={18} />
    </button>
  );
}
