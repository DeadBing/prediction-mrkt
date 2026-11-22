export function isPublicSourceUrl(value?: string | null): value is string {
  if (!value?.trim()) return false;
  try {
    const url = new URL(value.trim());
    return value.trim().length <= 2_048 && (url.protocol === "http:" || url.protocol === "https:") && !url.username && !url.password;
  } catch {
    return false;
  }
}
