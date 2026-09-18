import type { Metadata } from "next";
import { AuthCard } from "@/components/auth-card";
import { AuthScene } from "@/components/auth-scene";
import { pick } from "@/lib/locale";
import { getServerLocale } from "@/lib/server-locale";

export async function generateMetadata(): Promise<Metadata> {
  const locale = await getServerLocale();
  return { title: pick(locale, "Вход", "Sign in"), robots: { index: false, follow: true } };
}

interface LoginPageProps {
  searchParams: Promise<{ oauth_error?: string | string[] }>;
}

export default async function LoginPage({ searchParams }: LoginPageProps) {
  const oauthErrorParam = (await searchParams).oauth_error;
  const oauthError = Array.isArray(oauthErrorParam) ? oauthErrorParam[0] : oauthErrorParam;
  return <div className="shell auth-page"><AuthScene /><AuthCard mode="login" oauthError={oauthError} /></div>;
}
