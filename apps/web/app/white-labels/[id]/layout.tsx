import { notFound } from "next/navigation";
import { SiteFrame } from "@/components/site-frame";
import { getWhiteLabelPreview } from "@/lib/white-label-request";

export default async function BrandLayout({ children, params }: Readonly<{
  children: React.ReactNode;
  params: Promise<{ id: string }>;
}>) {
  const { id } = await params;
  const brand = await getWhiteLabelPreview(id);
  if (!brand) notFound();
  return <SiteFrame brand={brand}>{children}</SiteFrame>;
}
