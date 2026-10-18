import { NextResponse, type NextRequest } from "next/server";
import { brandIdFromPath, whiteLabelHeader, whiteLabelToken } from "@/lib/white-label-path";

/**
 * Names the white label of every page request (ADR 0004): the brand ID on `/white-labels/{id}/…`, `platform`
 * elsewhere. Server reads forward it to the API, which filters the catalog and accepts registrations for that white
 * label. A value sent by the browser is always overwritten, so a page cannot claim another white label.
 */
export function proxy(request: NextRequest) {
  const headers = new Headers(request.headers);
  headers.set(whiteLabelHeader, whiteLabelToken(brandIdFromPath(request.nextUrl.pathname)));
  return NextResponse.next({ request: { headers } });
}

export const config = {
  matcher: ["/((?!api|hubs|_next/static|_next/image|favicon.ico|apple-icon.png|icon.svg|robots.txt|sitemap.xml).*)"],
};
