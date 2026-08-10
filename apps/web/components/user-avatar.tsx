interface UserAvatarProps {
  initials: string;
  imageUrl?: string | null;
  size?: "sm" | "md" | "lg" | "xl";
  accent?: "lime" | "blue" | "orange";
}

export function UserAvatar({ initials, imageUrl, size = "md", accent = "lime" }: UserAvatarProps) {
  return (
    <span
      className={`avatar avatar-${size} avatar-${accent} ${imageUrl ? "avatar-image" : ""}`}
      style={imageUrl ? { backgroundImage: `url(${JSON.stringify(imageUrl)})` } : undefined}
      aria-hidden="true"
    >
      {initials}
    </span>
  );
}
