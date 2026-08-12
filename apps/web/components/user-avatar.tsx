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
      aria-hidden="true"
    >
      {imageUrl ? <img src={imageUrl} alt="" /> : initials}
    </span>
  );
}
