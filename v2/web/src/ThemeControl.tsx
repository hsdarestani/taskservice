import { Monitor, Moon, Sun } from 'lucide-react';
import { chooseTheme, useThemePreference } from './theme';
import { useLocale } from './locale';

export function ThemeControl() {
  const mode = useThemePreference();
  const en = useLocale() === 'en';
  const Icon = mode === 'system' ? Monitor : mode === 'dark' ? Moon : Sun;
  return <label className="theme-control">
    <Icon size={17} aria-hidden/>
    <span className="sr-only">{en ? 'Appearance' : 'Darstellung'}</span>
    <select aria-label={en ? 'Appearance' : 'Darstellung'} value={mode} onChange={e => chooseTheme(e.currentTarget.value)}>
      <option value="system">{en ? 'System' : 'System'}</option>
      <option value="light">{en ? 'Light' : 'Hell'}</option>
      <option value="dark">{en ? 'Dark' : 'Dunkel'}</option>
    </select>
  </label>;
}
