import type { CreateCategoryInput, CreateSubcategoryInput } from "./admin-types";
import { createMockCatalog } from "./catalog";
import { mockCategoryRows } from "./mock-catalog-data";

const catalog = () => createMockCatalog(window.localStorage, mockCategoryRows);
export const getMockCategories = async () => catalog().read();
export const createMockCategory = async (input: CreateCategoryInput) => catalog().createCategory(input);
export const createMockSubcategory = async (categoryId: string, input: CreateSubcategoryInput) => catalog().createSubcategory(categoryId, input);
