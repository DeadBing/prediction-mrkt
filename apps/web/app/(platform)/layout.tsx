import { SiteFrame } from "@/components/site-frame";

export default function PlatformLayout({ children }: Readonly<{ children: React.ReactNode }>) {
  return <SiteFrame>{children}</SiteFrame>;
}
