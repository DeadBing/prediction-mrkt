type BrandMarkProps = {
  size?: number;
  className?: string;
};

export function BrandMark({ size = 28, className }: BrandMarkProps) {
  return (
    <svg
      className={className ? `brand-mark ${className}` : "brand-mark"}
      width={size}
      height={size}
      viewBox="0 0 32 32"
      aria-hidden="true"
    >
      <rect className="brand-mark-tile" width="32" height="32" rx="8" />
      <path
        className="brand-mark-glyph"
        d="M8.6 8.5 16 15.9 23.4 8.5"
        fill="none"
        strokeWidth="3"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
      <path
        className="brand-mark-glyph"
        d="M8.6 23.5 16 16.1 23.4 23.5"
        fill="none"
        strokeWidth="3"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
      <circle className="brand-mark-node" cx="16" cy="16" r="2.4" />
    </svg>
  );
}

export function BrandWord({ className }: { className?: string }) {
  return <span className={className ? `brand-word ${className}` : "brand-word"}>Premarex</span>;
}
