import type { Metadata } from "next";
import { redirect } from "next/navigation";
import { AuthCard } from "@/components/auth-card";
import { AuthScene } from "@/components/auth-scene";
import { pick } from "@/lib/locale";
import { getServerLocale } from "@/lib/server-locale";
import { hasActiveSession } from "@/lib/server-session";

export async function generateMetadata(): Promise<Metadata> {
  const locale = await getServerLocale();
  return { title: pick(locale, "Вход", "Sign in") };
}

interface LoginPageProps {
  searchParams: Promise<{ oauth_error?: string | string[] }>;
}

export const dynamic = "force-dynamic";

export default async function LoginPage({ searchParams }: LoginPageProps) {
  if (await hasActiveSession()) redirect("/portfolio");
  const oauthErrorParam = (await searchParams).oauth_error;
  const oauthError = Array.isArray(oauthErrorParam) ? oauthErrorParam[0] : oauthErrorParam;
  return <div className="shell auth-page"><AuthScene /><AuthCard mode="login" oauthError={oauthError} /></div>;
}
