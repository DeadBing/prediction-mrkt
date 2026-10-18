"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import type { ComponentProps } from "react";
import { brandBasePath, brandIdFromPath, stripBrandPath, withBrandPath } from "@/lib/white-label-path";

/** The base path of the white label the visitor is on; empty on the platform. */
export function useBrandBasePath(): string {
  return brandBasePath(brandIdFromPath(usePathname()));
}

/** Maps a platform path onto the current white label, so navigation never leaves the brand. */
export function useSitePath(): (href: string) => string {
  const base = useBrandBasePath();
  return (href: string) => withBrandPath(base, href);
}

/** The current path without the brand prefix, for active-link checks shared with the platform. */
export function useSitePathname(): string {
  const pathname = usePathname() ?? "/";
  return stripBrandPath(pathname, brandBasePath(brandIdFromPath(pathname)));
}

/** `next/link` that keeps the visitor on the current white label. */
export function SiteLink({ href, ...props }: ComponentProps<typeof Link>) {
  const sitePath = useSitePath();
  return <Link href={typeof href === "string" ? sitePath(href) : href} {...props} />;
}
