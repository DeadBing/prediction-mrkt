import type { Metadata } from "next";
import { AdminLogin } from "@/components/admin-login";

export const metadata: Metadata = {
  title: "Вход",
  description: "Вход в операционную панель Qanta",
};

export default function LoginPage() {
  return <AdminLogin />;
}
