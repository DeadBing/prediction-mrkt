import { redirect } from "next/navigation";

// The market list lives on the home page; /markets is only a parent of /markets/{slug},
// so send visitors and stale links to the real list instead of a 404.
export default function MarketsIndexPage() {
  redirect("/");
}
