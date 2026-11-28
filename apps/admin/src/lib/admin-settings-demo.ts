import type * as api from "./admin-client-api";
import { AdminClientApiError } from "./admin-client-api";

export type SettingsApi = Pick<typeof api, "getWhiteLabelOptions" | "getWhiteLabelSelector" | "getAdministrators" | "getAdminRoles" |
  "getAdminPermissions" | "createAdministrator" | "updateAdministrator" | "resetAdministratorPassword" |
  "createAdminRole" | "updateAdminRole" | "deleteAdminRole" | "getCatalogAccess" | "setCategoryAccess" | "setEventAccess" | "setMarketsEnabled">;

export interface DemoSettingsSeed {
  brands: api.WhiteLabelOption[];
  categories: api.CatalogAccessSnapshot["categories"];
  events: api.CatalogAccessSnapshot["events"];
}

/** A preview is local to the mounted workspace. Credentials are never sent or persisted. */
export function createDemoSettings(seed: DemoSettingsSeed): SettingsApi {
  const platform = seed.brands.find(brand => brand.isPlatform)!;
  const role: api.AdminRoleRow = { id: "demo-reader", key: "Reader", name: "Наблюдатель", nameEn: "Viewer",
    isSystem: true, whiteLabelId: null, whiteLabelName: null, platformOnly: false, permissions: ["markets.read"], assignable: true };
  const roles = new Map([[role.id, role]]);
  const now = new Date().toISOString();
  const admins = new Map<string, api.AdministratorRow>([["mock-admin", { id: "mock-admin", displayName: "Mock Admin",
    email: "mock@puls.local", roleId: role.id, roleKey: role.key, roleName: role.name, whiteLabelId: platform.id,
    whiteLabelName: platform.name, isPlatform: true, isSuperAdmin: true, status: "Active", createdAt: now, updatedAt: now, isSelf: true }]]);
  const snapshots = new Map(seed.brands.map(brand => [brand.id, { whiteLabelId: brand.id, whiteLabelName: brand.name,
    marketsEnabled: true, canManagePlatform: true, canManageTenant: true, categories: structuredClone(seed.categories), events: structuredClone(seed.events) }]));
  function requireRow<T>(value: T | undefined): T {
    if (!value) throw new AdminClientApiError(404, "Запись не найдена");
    return value;
  }
  function validatePassword(password: string) {
    if (password.length < 10 || !/[A-Z]/.test(password) || !/[a-z]/.test(password) || !/\d/.test(password) || !/[^a-zA-Z0-9]/.test(password))
      throw new AdminClientApiError(400, "Пароль: минимум 10 символов, заглавная и строчная буквы, цифра и специальный знак.");
  }
  function updateAccess(brand: string, kind: "categories" | "events", id: string, changes: api.CatalogAccessChange) {
    const row = requireRow(requireRow(snapshots.get(brand))[kind].find(item => item.id === id));
    return Object.assign(row, changes);
  }
  return {
    async getWhiteLabelOptions() { return seed.brands; },
    async getWhiteLabelSelector() { return seed.brands.map(({ id, name, isPlatform, deactivated }) => ({ id, name, isPlatform, deactivated })); },
    async getAdministrators(id) { return structuredClone([...admins.values()].filter(row => !id || row.whiteLabelId === id)); },
    async getAdminRoles(id) { return structuredClone([...roles.values()].filter(row => row.isSystem || !id || row.whiteLabelId === id)); },
    async getAdminPermissions() { return [{ key: "markets.read", section: "markets", nameRu: "Просмотр рынков", nameEn: "View markets", platformOnly: false }]; },
    async createAdministrator(input) {
      validatePassword(input.password);
      if ([...admins.values()].some(row => row.email.toLowerCase() === input.email.trim().toLowerCase())) throw new AdminClientApiError(409, "Адрес электронной почты уже используется");
      const brand = requireRow(seed.brands.find(row => row.id === (input.whiteLabelId ?? platform.id)));
      const assigned = requireRow(roles.get(input.roleId));
      const id = crypto.randomUUID();
      admins.set(id, { id, email: input.email, displayName: input.displayName, roleId: assigned.id, roleName: assigned.name, roleKey: assigned.key,
        whiteLabelName: brand.name, whiteLabelId: brand.id, isPlatform: brand.isPlatform, isSuperAdmin: false, isSelf: false, status: "Active", createdAt: now, updatedAt: now });
      return { id };
    },
    async updateAdministrator(id, input) {
      const row = requireRow(admins.get(id));
      Object.assign(row, input, { updatedAt: new Date().toISOString() });
      if (input.roleId) { const next = requireRow(roles.get(input.roleId)); row.roleKey = next.key; row.roleName = next.name; }
      return { id };
    },
    async resetAdministratorPassword(id, password) { requireRow(admins.get(id)); validatePassword(password); return { id }; },
    async createAdminRole(input) {
      const id = crypto.randomUUID();
      const brand = requireRow(seed.brands.find(row => row.id === (input.whiteLabelId ?? platform.id)));
      roles.set(id, { ...role, id, key: null, name: input.name, nameEn: input.name, isSystem: false, whiteLabelId: brand.id, whiteLabelName: brand.name, permissions: input.permissions });
      return { id };
    },
    async updateAdminRole(id, input) { Object.assign(requireRow(roles.get(id)), input, { nameEn: input.name }); return { id }; },
    async deleteAdminRole(id) {
      if ([...admins.values()].some(row => row.roleId === id)) throw new AdminClientApiError(409, "Роль назначена администраторам и не может быть удалена.");
      roles.delete(id);
    },
    async getCatalogAccess(id, search) {
      const result = structuredClone(requireRow(snapshots.get(id)));
      if (search?.trim()) result.events = result.events.filter(row => row.title.toLowerCase().includes(search.trim().toLowerCase()));
      return result;
    },
    async setCategoryAccess(brand, id, input) { return updateAccess(brand, "categories", id, input); },
    async setEventAccess(brand, id, input) { return updateAccess(brand, "events", id, input); },
    async setMarketsEnabled(id, enabled) { const row = requireRow(snapshots.get(id)); row.marketsEnabled = enabled; return { id, marketsEnabled: enabled }; },
  };
}
