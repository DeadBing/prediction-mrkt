import type { Metadata } from "next";
import { AuthCard } from "@/components/auth-card";
import { AuthScene } from "@/components/auth-scene";

export const metadata: Metadata = { title: "Регистрация" };

interface RegisterPageProps {
  searchParams: Promise<{ oauth_error?: string | string[] }>;
}

export default async function RegisterPage({ searchParams }: RegisterPageProps) {
  const oauthErrorParam = (await searchParams).oauth_error;
  const oauthError = Array.isArray(oauthErrorParam) ? oauthErrorParam[0] : oauthErrorParam;
  return <div className="shell auth-page"><AuthScene register /><AuthCard mode="register" oauthError={oauthError} /></div>;
}
