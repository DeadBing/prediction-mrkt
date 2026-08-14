export function BrandMark({ className }: { className?: string }) {
  return (
    <svg className={className} viewBox="0 0 32 32" fill="currentColor" aria-hidden="true">
      <path
        fillRule="evenodd"
        d="M5 4.5h10.2c5 0 8 3 8 7.3s-3 7.3-8 7.3H8.4V27.5H5V4.5Zm3.4 3.3v8h6.6c2.7 0 4.3-1.7 4.3-4s-1.6-4-4.3-4H8.4Z"
      />
      <circle cx="25.8" cy="11.8" r="2.6" />
    </svg>
  );
}
