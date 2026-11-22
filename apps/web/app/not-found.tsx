import { NotFoundContent } from "@/components/not-found-content";
import { SiteFrame } from "@/components/site-frame";

export default function NotFound() {
  return <SiteFrame><NotFoundContent platform /></SiteFrame>;
}
