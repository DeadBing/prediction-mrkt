import type { Metadata } from "next";
import { AuthCard } from "@/components/auth-card";
import { AuthScene } from "@/components/auth-scene";

export const metadata: Metadata = { title: "Вход" };

interface LoginPageProps {
  searchParams: Promise<{ oauth_error?: string | string[] }>;
}

export default async function LoginPage({ searchParams }: LoginPageProps) {
  const oauthErrorParam = (await searchParams).oauth_error;
  const oauthError = Array.isArray(oauthErrorParam) ? oauthErrorParam[0] : oauthErrorParam;
  return <div className="shell auth-page"><AuthScene /><AuthCard mode="login" oauthError={oauthError} /></div>;
}
