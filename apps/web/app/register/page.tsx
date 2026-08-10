import type { Metadata } from "next";
import { AuthCard } from "@/components/auth-card";
import { AuthScene } from "@/components/auth-scene";

export const metadata: Metadata = { title: "Регистрация" };

export default function RegisterPage() {
  return <div className="shell auth-page"><AuthScene register /><AuthCard mode="register" /></div>;
}
