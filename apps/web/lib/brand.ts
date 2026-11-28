export const brandName = "Premarex";
export const brandDomain = "premarex.com";
export const sessionChangedEvent = "premarex:session-changed";

const credentialsChanged = "premarex:credentials-changed";

export function notifyCredentialsChanged() {
  window.dispatchEvent(new CustomEvent(sessionChangedEvent, { detail: credentialsChanged }));
  try { localStorage.setItem(credentialsChanged, crypto.randomUUID()); } catch { /* This tab has already been notified. */ }
}

// A wallet snapshot also uses sessionChangedEvent. Only a replaced authentication
// cookie requires a new SignalR handshake. Storage events reach the other tabs.
export function subscribeSessionChanges(listener: () => void, credentialsOnly = false) {
  const onSession = (event: Event) => {
    if (!credentialsOnly || (event instanceof CustomEvent && event.detail === credentialsChanged)) listener();
  };
  const onStorage = (event: StorageEvent) => { if (event.key === credentialsChanged) listener(); };
  window.addEventListener(sessionChangedEvent, onSession);
  window.addEventListener("storage", onStorage);
  return () => {
    window.removeEventListener(sessionChangedEvent, onSession);
    window.removeEventListener("storage", onStorage);
  };
}
