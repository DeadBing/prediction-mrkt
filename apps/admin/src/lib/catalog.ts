import type { CategoryOption, CreateCategoryInput, CreateSubcategoryInput } from "./admin-types";

export function activeEventCategories(categories: readonly CategoryOption[]): CategoryOption[] {
  return categories.filter((category) => category.isActive !== false).map((category) => ({
    ...category, subcategories: (category.subcategories ?? []).filter((child) => child.isActive !== false),
  }));
}

export function eventCatalogError(categories: readonly CategoryOption[], categoryId: string, subcategoryId: string | null): string | null {
  const category = categories.find((item) => item.id === categoryId);
  if (!category) return "Категория не найдена";
  if (category.isActive === false) return "Категория неактивна";
  if (!subcategoryId) return null;
  const child = categories.flatMap((item) => item.subcategories ?? []).find((item) => item.id === subcategoryId);
  if (!child) return "Подкатегория не найдена";
  if (!(category.subcategories ?? []).some((item) => item.id === child.id)) return "Подкатегория не относится к выбранной категории";
  return child.isActive === false ? "Подкатегория неактивна" : null;
}

type CatalogStorage = Pick<Storage, "getItem" | "setItem">;
const storageKey = "premarex:admin:mock-catalog:v1";

function requiredTitle(value: string): string {
  const title = value.trim();
  if (!title || title.length > 120) throw new Error("Название обязательно и не длиннее 120 символов.");
  return title;
}

function slugFromTitle(title: string): string {
  const slug = title.trim().toLowerCase().replace(/\s+/gu, "-").replace(/[^\p{L}\p{Nd}-]/gu, "")
    .replace(/-+/g, "-").replace(/^-|-$/g, "").slice(0, 100).replace(/-$/g, "");
  if (!slug) throw new Error("Не удалось построить slug из названия. Используйте буквы, цифры или дефисы.");
  return slug;
}

/** Browser-owned demo data shared by the manager and wizard, including across page reloads. */
export function createMockCatalog(storage: CatalogStorage, seed: readonly CategoryOption[]) {
  const read = (): CategoryOption[] => {
    const saved = storage.getItem(storageKey);
    return saved ? JSON.parse(saved) as CategoryOption[] : structuredClone([...seed]);
  };
  const save = (categories: CategoryOption[]) => {
    storage.setItem(storageKey, JSON.stringify(categories));
    return categories;
  };
  return {
    read,
    createCategory(input: CreateCategoryInput) {
      const title = requiredTitle(input.title);
      const slug = slugFromTitle(title);
      const categories = read();
      if (categories.some((item) => item.slug === slug)) throw new Error("Категория с таким названием уже есть");
      const id = `mock-category:${slug}`;
      const child = input.subcategoryTitle?.trim();
      const children = child ? [{ id: `mock-subcategory:${id}:${slugFromTitle(requiredTitle(child))}`, slug: slugFromTitle(child), title: child, isActive: true, sortOrder: 0 }] : [];
      return save([...categories, { id, slug, title, isActive: true, sortOrder: 0, subcategories: children }]);
    },
    createSubcategory(categoryId: string, input: CreateSubcategoryInput) {
      const categories = read();
      const parent = categories.find((item) => item.id === categoryId);
      if (!parent) throw new Error("Категория не найдена");
      const title = requiredTitle(input.title);
      const slug = slugFromTitle(title);
      if (parent.subcategories.some((item) => item.slug === slug)) throw new Error("Подкатегория с таким названием уже есть в этой категории");
      parent.subcategories.push({ id: `mock-subcategory:${categoryId}:${slug}`, slug, title, isActive: true, sortOrder: 0 });
      return save(categories);
    },
  };
}
