export const themeCookieName = "premarex_theme";
export const legacyThemeCookieName = "qanta_theme";

export const themes = ["dark", "light"] as const;

export type Theme = (typeof themes)[number];

export const defaultTheme: Theme = "dark";

export function parseTheme(value: string | null | undefined): Theme {
  return value === "light" ? "light" : defaultTheme;
}

export function readStoredTheme(getCookie: (name: string) => string | undefined | null): Theme {
  return parseTheme(getCookie(themeCookieName) ?? getCookie(legacyThemeCookieName));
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
  document.cookie = `${legacyThemeCookieName}=; Path=/; Max-Age=0; SameSite=Lax`;
  document.documentElement.dataset.theme = theme;
  document.documentElement.style.colorScheme = theme;
  themeListeners.forEach((listener) => listener());
}

export const themeInitScript = `(function(){try{var r=function(n){var m=document.cookie.match(new RegExp("(?:^|; )"+n+"=([^;]*)"));return m&&m[1];};var raw=r("${themeCookieName}")||r("${legacyThemeCookieName}");var t=raw==="light"?"light":"dark";if(!r("${themeCookieName}")&&r("${legacyThemeCookieName}")){document.cookie="${themeCookieName}="+t+"; Path=/; Max-Age=31536000; SameSite=Lax";document.cookie="${legacyThemeCookieName}=; Path=/; Max-Age=0; SameSite=Lax";}var d=document.documentElement;d.dataset.theme=t;d.style.colorScheme=t;}catch(e){}})();`;
