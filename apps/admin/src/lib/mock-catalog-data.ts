import type { CategoryOption } from "./admin-types";

export const mockCategoryRows: CategoryOption[] = [
  { id: "mock-crypto", slug: "crypto", title: "Криптовалюты", isActive: true, sortOrder: 0, subcategories: [] },
  { id: "mock-economy", slug: "economy", title: "Экономика", isActive: true, sortOrder: 1, subcategories: [] },
  { id: "mock-politics", slug: "politics", title: "Политика", isActive: true, sortOrder: 2, subcategories: [] },
  { id: "mock-sports", slug: "sports", title: "Спорт", isActive: true, sortOrder: 3, subcategories: [] },
  {
    id: "mock-natural",
    slug: "natural",
    title: "Природа",
    isActive: true,
    sortOrder: 4,
    subcategories: [
      { id: "mock-weather", slug: "weather", title: "Погода", isActive: true, sortOrder: 0 },
      { id: "mock-earthquakes", slug: "earthquakes", title: "Землетрясения", isActive: true, sortOrder: 1 },
    ],
  },
];
