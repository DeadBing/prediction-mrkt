import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { SiteFrame } from "@/components/site-frame";
import { getWhiteLabelPreview } from "@/lib/white-label-request";

type BrandLayoutProps = Readonly<{ children: React.ReactNode; params: Promise<{ brandId: string }> }>;

/**
 * Every page under a brand names the brand, never the platform: inner pages reuse the platform pages, and this
 * template replaces the platform name in their titles. Brand pages stay out of search indexes like the home page.
 */
export async function generateMetadata({ params }: Pick<BrandLayoutProps, "params">): Promise<Metadata> {
  const { brandId } = await params;
  const brand = await getWhiteLabelPreview(brandId);
  if (!brand) return {};
  return {
    title: { default: brand.name, template: `%s · ${brand.name}` },
    applicationName: brand.name,
    description: brand.name,
    openGraph: { siteName: brand.name, title: brand.name, images: [] },
    twitter: { card: "summary", title: brand.name, images: [] },
    robots: { index: false, follow: false },
    icons: brand.faviconUrl ? { icon: brand.faviconUrl } : {},
  };
}

export default async function BrandLayout({ children, params }: BrandLayoutProps) {
  const { brandId: id } = await params;
  const brand = await getWhiteLabelPreview(id);
  if (!brand) notFound();
  return <SiteFrame brand={brand}>{children}</SiteFrame>;
}
