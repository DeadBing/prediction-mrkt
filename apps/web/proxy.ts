import { NextResponse } from "next/server";
import type { NextRequest } from "next/server";

/**
 * Forwards the request path to the server render.
 *
 * A white-label brand page has to repaint the whole document — header, footer and body — from the brand's palette,
 * and the header and footer are rendered by the root layout, above the page. A layout cannot read the params of a
 * segment below it, so the brand identifier has to arrive some other way; this header is the smallest one.
 *
 * The matcher is limited to the brand routes, so no other request pays for this.
 */
export const config = { matcher: "/white-labels/:path*" };

export const requestPathHeader = "x-premarex-path";

export function proxy(request: NextRequest) {
  const headers = new Headers(request.headers);
  headers.set(requestPathHeader, request.nextUrl.pathname);
  return NextResponse.next({ request: { headers } });
}
