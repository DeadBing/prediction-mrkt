export const themeCookieName = "premarex_theme";

export const themes = ["dark", "light"] as const;

export type Theme = (typeof themes)[number];

export const defaultTheme: Theme = "dark";

export function parseTheme(value: string | null | undefined): Theme {
  return value === "light" ? "light" : defaultTheme;
}

const themeListeners = new Set<() => void>();

export function subscribeTheme(onStoreChange: () => void) {
  themeListeners.add(onStoreChange);
  return () => {
    themeListeners.delete(onStoreChange);
  };
}

export function getThemeSnapshot(): Theme {
  return parseTheme(document.documentElement.dataset.theme);
}

export function applyTheme(theme: Theme) {
  document.cookie = `${themeCookieName}=${theme}; Path=/; Max-Age=31536000; SameSite=Lax`;
  document.documentElement.dataset.theme = theme;
  document.documentElement.style.colorScheme = theme;
  themeListeners.forEach((listener) => listener());
}

export const themeInitScript = `(function(){try{var m=document.cookie.match(/(?:^|; )${themeCookieName}=([^;]*)/);var t=m&&m[1]==="light"?"light":"dark";var d=document.documentElement;d.dataset.theme=t;d.style.colorScheme=t;}catch(e){}})();`;
