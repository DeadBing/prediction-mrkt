interface MiniLineProps {
  points: number[];
  positive?: boolean;
  label: string;
  className?: string;
}

export function MiniLine({ points, positive = true, label, className = "" }: MiniLineProps) {
  const min = Math.min(...points);
  const max = Math.max(...points);
  const span = Math.max(1, max - min);
  const plotted = points
    .map((point, index) => {
      const x = (index / Math.max(1, points.length - 1)) * 100;
      const y = 36 - ((point - min) / span) * 30;
      return `${x},${y}`;
    })
    .join(" ");

  return (
    <svg
      className={`mini-line ${positive ? "is-positive" : "is-negative"} ${className}`}
      viewBox="0 0 100 40"
      role="img"
      aria-label={label}
      preserveAspectRatio="none"
    >
      <polyline points={plotted} fill="none" vectorEffect="non-scaling-stroke" />
    </svg>
  );
}
