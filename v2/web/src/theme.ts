import { useSyncExternalStore } from 'react';

export type ThemePreference = 'system' | 'light' | 'dark';
const preferenceKey = 'taskservice.theme';
const changed = 'taskservice-theme-change';
const mediaQuery = '(prefers-color-scheme: dark)';
let temporary: ThemePreference | undefined;

export function parseTheme(value: unknown): ThemePreference {
  return value === 'light' || value === 'dark' ? value : 'system';
}
export function resolveTheme(preference: ThemePreference, systemDark: boolean): 'light' | 'dark' {
  return preference === 'system' ? (systemDark ? 'dark' : 'light') : preference;
}
function read(): ThemePreference {
  if (temporary) return temporary;
  try { return parseTheme(localStorage.getItem(preferenceKey)); }
  catch { return 'system'; }
}
function apply() {
  const mode = resolveTheme(read(), window.matchMedia(mediaQuery).matches);
  const root = document.documentElement;
  if (root.dataset.theme !== mode) {
    // Apply the paired palette atomically, without interpolating text on the new surface.
    root.setAttribute('data-theme-switching', '');
    void root.offsetWidth;
    root.dataset.theme = mode;
    root.style.colorScheme = mode;
    void root.offsetWidth;
    requestAnimationFrame(() => requestAnimationFrame(() => root.removeAttribute('data-theme-switching')));
  }
  document.querySelector('meta[name="theme-color"]')?.setAttribute('content', mode === 'dark' ? '#111c2d' : '#075aca');
}
export function initializeTheme() {
  apply();
  window.matchMedia(mediaQuery).addEventListener('change', apply);
  window.addEventListener('storage', event => {
    if (event.key === preferenceKey || event.key === null) { temporary = undefined; apply(); }
  });
}
function subscribe(listener: () => void) {
  const onStorage = (event: StorageEvent) => {
    if (event.key === preferenceKey || event.key === null) listener();
  };
  window.addEventListener('storage', onStorage);
  window.addEventListener(changed, listener);
  return () => {
    window.removeEventListener('storage', onStorage);
    window.removeEventListener(changed, listener);
  };
}
export function useThemePreference() { return useSyncExternalStore(subscribe, read); }
export function chooseTheme(value: unknown) {
  const next = parseTheme(value);
  try { localStorage.setItem(preferenceKey, next); temporary = undefined; }
  catch { temporary = next; }
  apply();
  window.dispatchEvent(new Event(changed));
}
