import { chooseLocale, useLocale } from './locale';
export function LanguageControl() {
  const lang = useLocale();
  return <label className="workspace-language"><select aria-label={lang === 'de' ? 'Sprache' : 'Language'} value={lang} onChange={e=>chooseLocale(e.currentTarget.value)}>
    <option value="de" lang="de">DE</option><option value="en" lang="en">EN</option>
  </select></label>;
}
