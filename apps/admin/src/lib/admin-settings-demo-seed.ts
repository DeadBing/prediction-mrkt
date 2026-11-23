import { eventRows, whiteLabelCatalog } from "./mock-data";
import type { DemoSettingsSeed } from "./admin-settings-demo";

export function demoSettingsSeed(): DemoSettingsSeed {
  const defaults = { allowedByPlatform: true, enabledByTenant: true };
  return {
    brands: [
      { id: "6f1b8c9e-0000-4000-8000-000000000001", name: "Premarex", slug: "platform", status: "Active", host: null, disabledAt: null, isPlatform: true, deactivated: false },
      ...whiteLabelCatalog.items.map(({ id, name, slug, status, host, disabledAt }) => ({ id, name, slug, status, host, disabledAt, isPlatform: false, deactivated: !!disabledAt })),
    ],
    categories: [...new Map(eventRows.map(event => [(event.categorySlug ?? event.category), { ...defaults, id: (event.categorySlug ?? event.category), slug: (event.categorySlug ?? event.category), title: event.category, isActive: true }])).values()],
    events: eventRows.map(event => ({ ...defaults, id: event.id, categoryId: (event.categorySlug ?? event.category), title: event.title, startsAt: event.startsAt, createdAt: event.startsAt, openMarkets: event.liveMarketsCount })),
  };
}
