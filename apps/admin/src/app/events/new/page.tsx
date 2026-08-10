import { EventWizard } from "@/components/event-wizard";
import { isAdminApiConfigured } from "@/lib/admin-api";

export const metadata = { title: "Новое событие" };
export const dynamic = "force-dynamic";

export default function NewEventPage() {
  return <EventWizard mockMode={!isAdminApiConfigured()} />;
}
