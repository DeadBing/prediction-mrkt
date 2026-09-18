"use client";

import { useMemo, useState } from "react";
import { AdminClientApiError, createCategory, createSubcategory, getCategories } from "@/lib/admin-client-api";
import type { CategoryOption } from "@/lib/admin-types";
import { localizedCategoryTitle, localizedSubcategoryTitle } from "@/lib/catalog-localization";
import { useAdminI18n } from "@/i18n/provider";
import { Icon } from "./icon";
import { Badge } from "./ui";

type Feedback =
  | { status: "idle" }
  | { status: "pending" }
  | { status: "success"; message: string }
  | { status: "error"; message: string };

export function CategoryManager({
  initialCategories,
  mockMode,
}: {
  initialCategories: CategoryOption[];
  mockMode: boolean;
}) {
  const { locale, t } = useAdminI18n();
  const [categories, setCategories] = useState(initialCategories);
  const [categoryTitle, setCategoryTitle] = useState("");
  const [subcategoryTitle, setSubcategoryTitle] = useState("");
  const [extraTitles, setExtraTitles] = useState<Record<string, string>>({});
  const [feedback, setFeedback] = useState<Feedback>({ status: "idle" });

  const counts = useMemo(() => {
    const withChildren = categories.filter((category) => category.subcategories.length > 0).length;
    return { total: categories.length, withChildren, children: categories.reduce((sum, category) => sum + category.subcategories.length, 0) };
  }, [categories]);

  const submitCategory = async () => {
    const title = categoryTitle.trim();
    const child = subcategoryTitle.trim();
    if (!title) {
      setFeedback({ status: "error", message: t("Укажите название категории.") });
      return;
    }
    setFeedback({ status: "pending" });
    if (mockMode) {
      const slug = slugFromTitle(title);
      if (categories.some((category) => category.slug === slug)) {
        setFeedback({ status: "error", message: t("Категория с таким названием уже есть") });
        return;
      }
      const id = `mock-${slug}`;
      const created: CategoryOption = {
        id,
        slug,
        title,
        isActive: true,
        sortOrder: categories.length,
        subcategories: child
          ? [{ id: `${id}-${slugFromTitle(child)}`, slug: slugFromTitle(child), title: child, isActive: true, sortOrder: 0 }]
          : [],
      };
      setCategories((current) => [...current, created]);
      setCategoryTitle("");
      setSubcategoryTitle("");
      setFeedback({ status: "success", message: t(child ? "Категория и подкатегория созданы." : "Категория создана.") });
      return;
    }
    try {
      await createCategory({ title, subcategoryTitle: child || null });
      setCategories((await getCategories()).map(normalizeCategory));
      setCategoryTitle("");
      setSubcategoryTitle("");
      setFeedback({ status: "success", message: t(child ? "Категория и подкатегория созданы." : "Категория создана.") });
    } catch (error) {
      setFeedback({ status: "error", message: t(error instanceof AdminClientApiError || error instanceof Error ? error.message : "Не удалось создать категорию") });
    }
  };

  const submitExtraSubcategory = async (categoryId: string) => {
    const title = extraTitles[categoryId]?.trim() ?? "";
    if (!title) {
      setFeedback({ status: "error", message: t("Укажите название подкатегории.") });
      return;
    }
    const parent = categories.find((category) => category.id === categoryId);
    if (!parent) return;
    setFeedback({ status: "pending" });
    if (mockMode) {
      const slug = slugFromTitle(title);
      if (parent.subcategories.some((item) => item.slug === slug)) {
        setFeedback({ status: "error", message: t("Подкатегория с таким названием уже есть в этой категории") });
        return;
      }
      setCategories((current) => current.map((category) => category.id === categoryId
        ? { ...category, subcategories: [...category.subcategories, { id: `${categoryId}-${slug}`, slug, title, isActive: true, sortOrder: category.subcategories.length }] }
        : category));
      setExtraTitles((current) => ({ ...current, [categoryId]: "" }));
      setFeedback({ status: "success", message: t("Подкатегория добавлена.") });
      return;
    }
    try {
      await createSubcategory(categoryId, { title });
      setCategories((await getCategories()).map(normalizeCategory));
      setExtraTitles((current) => ({ ...current, [categoryId]: "" }));
      setFeedback({ status: "success", message: t("Подкатегория добавлена.") });
    } catch (error) {
      setFeedback({ status: "error", message: t(error instanceof AdminClientApiError || error instanceof Error ? error.message : "Не удалось добавить подкатегорию") });
    }
  };

  return (
    <section className="panel category-manager">
      <div className="panel__header">
        <div>
          <h2>{t("Категории")}</h2>
          <p>{t("Events отображаются в выбранной категории. Подкатегория необязательна.")}</p>
        </div>
        <Badge tone="info">{t("Категорий · {count}", { count: counts.total })}</Badge>
      </div>

      <form className="category-manager__create" onSubmit={(event) => { event.preventDefault(); void submitCategory(); }}>
        <label className="field">
          <span>{t("Название категории")}</span>
          <input value={categoryTitle} maxLength={120} onChange={(event) => setCategoryTitle(event.target.value)} placeholder={t("Например: Sports")} />
        </label>
        <label className="field">
          <span>{t("Название подкатегории")}</span>
          <input value={subcategoryTitle} maxLength={120} onChange={(event) => setSubcategoryTitle(event.target.value)} placeholder={t("Необязательно · Weather")} />
        </label>
        <button type="submit" className="button button--primary" disabled={feedback.status === "pending"}>
          {feedback.status === "pending" ? <span className="button-spinner" /> : <Icon name="plus" width={16} height={16} />}
          {t("Создать категорию")}
        </button>
      </form>

      {feedback.status === "error" || feedback.status === "success" ? (
        <div className={`action-feedback action-feedback--${feedback.status}`} role="status">
          <Icon name={feedback.status === "success" ? "check" : "flag"} width={16} height={16} />
          <span>{feedback.message}</span>
        </div>
      ) : null}

      {categories.length ? (
        <div className="category-manager__list">
          {categories.map((category) => {
            const title = localizedCategoryTitle(category.title, category.slug, locale);
            return (
              <article className="category-card" key={category.id}>
                <div className="category-card__head">
                  <span className={`category-mark category-mark--${category.slug}`}>{title.slice(0, 1)}</span>
                  <div>
                    <strong>{title}</strong>
                    <small>{category.slug}{category.subcategories.length ? ` · ${t("Подкатегорий · {count}", { count: category.subcategories.length })}` : ` · ${t("без подкатегории")}`}</small>
                  </div>
                </div>
                {category.subcategories.length ? (
                  <ul className="category-card__children">
                    {category.subcategories.map((item) => (
                      <li key={item.id}>{localizedSubcategoryTitle(item.title, item.slug, locale)}</li>
                    ))}
                  </ul>
                ) : null}
                <form className="category-card__add" onSubmit={(event) => { event.preventDefault(); void submitExtraSubcategory(category.id); }}>
                  <input
                    value={extraTitles[category.id] ?? ""}
                    maxLength={120}
                    onChange={(event) => setExtraTitles((current) => ({ ...current, [category.id]: event.target.value }))}
                    placeholder={t("Ещё подкатегория")}
                    aria-label={t("Название подкатегории")}
                  />
                  <button type="submit" className="button button--secondary" disabled={feedback.status === "pending"}>{t("Добавить")}</button>
                </form>
              </article>
            );
          })}
        </div>
      ) : (
        <div className="panel-empty"><strong>{t("Категорий пока нет")}</strong><span>{t("Создайте первую категорию, затем событие внутри неё.")}</span></div>
      )}
    </section>
  );
}

function normalizeCategory(category: CategoryOption): CategoryOption {
  return { ...category, subcategories: category.subcategories ?? [] };
}

function slugFromTitle(title: string): string {
  return title.trim().toLocaleLowerCase("en").replaceAll(/\s+/g, "-").replaceAll(/[^a-z0-9-]/g, "").replaceAll(/-+/g, "-").replaceAll(/^-|-$/g, "") || "category";
}
