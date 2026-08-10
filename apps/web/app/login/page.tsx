import type { Metadata } from "next";
import { AuthCard } from "@/components/auth-card";
import { AuthScene } from "@/components/auth-scene";

export const metadata: Metadata = { title: "Вход" };

export default function LoginPage() {
  return <div className="shell auth-page"><AuthScene /><AuthCard mode="login" /></div>;
}
