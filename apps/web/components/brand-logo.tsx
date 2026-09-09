import { brandInitials } from "@/lib/white-label-chrome";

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

/**
 * The mark shown in the header and footer: the platform glyph, a white-label logo image, or that brand's initials
 * when it gave no image. The glyph and the initials tile both paint from the palette custom properties, so a brand
 * mark takes the brand's accent without any per-brand styling.
 */
export function BrandLogo({
  brand,
  size = 28,
}: {
  brand?: { name: string; logoUrl: string | null } | null;
  size?: number;
}) {
  if (!brand) return <BrandMark size={size} />;
  if (brand.logoUrl) {
    return (
      // eslint-disable-next-line @next/next/no-img-element -- an arbitrary brand URL cannot be pre-declared for next/image
      <img className="brand-mark brand-mark-image" src={brand.logoUrl} alt="" width={size} height={size} />
    );
  }

  return (
    <span className="brand-mark brand-mark-initials" style={{ width: size, height: size }} aria-hidden="true">
      {brandInitials(brand.name)}
    </span>
  );
}
