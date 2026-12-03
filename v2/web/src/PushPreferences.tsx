import { useState } from 'react';
import { send } from './api';
import { useOwnerLocale } from './ownerLocale';
import { useLoad } from './useLoad';

type PushStatus = { available: false } | { available: true; subscribed: boolean; endpointHash: string | null; publicKey: string };

export async function clearPushNotifications() {
  if (!('serviceWorker' in navigator)) return;
  const registration = await navigator.serviceWorker.getRegistration('/');
  const notifications = await registration?.getNotifications({ tag: 'taskservice-account-update' });
  notifications?.forEach(notification => notification.close());
}

export function PushPreferences({ api, token }: { api: string; token: string }) {
  const { t } = useOwnerLocale();
  const url = api + '/push/subscription';
  const [revision, setRevision] = useState(0);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [status, setStatus] = useState('');
  const response = useLoad<PushStatus>(url, revision);
  const supported = isSecureContext && 'Notification' in window && 'PushManager' in window &&
    'serviceWorker' in navigator;

  async function change(preference: Extract<PushStatus, { available: true }>) {
    setBusy(true);
    setError('');
    setStatus('');
    let created: PushSubscription | undefined;
    try {
      if (preference.subscribed) {
        await send(url + '/remove', {}, token);
        await clearPushNotifications().catch(() => {});
        if (supported) {
          const registration = await navigator.serviceWorker.getRegistration('/');
          const subscription = await registration?.pushManager.getSubscription();
          if (subscription) {
            const digest = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(new URL(subscription.endpoint).href));
            const hash = Array.from(new Uint8Array(digest), byte => byte.toString(16).padStart(2, '0')).join('');
            if (hash === preference.endpointHash) await subscription.unsubscribe().catch(() => {});
          }
        }
        setStatus(t('Browser-Benachrichtigungen deaktiviert.'));
      } else {
        const permission = await Notification.requestPermission();
        if (permission !== 'granted') {
          setError(t('Erlaube Benachrichtigungen in deinen Browser-Einstellungen.'));
          return;
        }
        // Interaction is explicit. Replace a browser subscription left by a previous login.
        const registration = await navigator.serviceWorker.getRegistration('/');
        if (!registration?.active) throw new Error(t('Dieses Gerät kann nicht für Benachrichtigungen registriert werden.'));
        const previous = await registration.pushManager.getSubscription();
        if (previous) await previous.unsubscribe();
        created = await registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: preference.publicKey });
        const { endpoint, keys } = created.toJSON();
        await send(url, { endpoint, p256dh: keys?.p256dh, auth: keys?.auth }, token);
        setStatus(t('Browser-Benachrichtigungen aktiviert.'));
      }
    } catch (cause) {
      await created?.unsubscribe().catch(() => {});
      setError(cause instanceof Error ? cause.message : t('Die Anfrage konnte nicht verarbeitet werden.'));
    } finally {
      setBusy(false);
      setRevision(value => value + 1);
    }
  }

  if (response.error) return <div>
    <p role="alert" className="notice">{response.error}</p>
    <button className="text-button" onClick={() => setRevision(value => value + 1)}>{t('Aktualisieren')}</button>
  </div>;
  const preference = response.data;
  if (!preference?.available) return null;
  return <div>
    <h3>{t('Browser-Benachrichtigungen für dieses Konto und Gerät')}</h3>
    {!supported && <p>{t('Browser-Benachrichtigungen sind in diesem Browser nicht verfügbar.')}</p>}
    {(supported || preference.subscribed) && <button className="text-button" disabled={busy}
      onClick={() => void change(preference)}>
      {t(preference.subscribed ? 'Deaktivieren' : 'Aktivieren')}
    </button>}
    {error && <p role="alert" className="notice">{error}</p>}
    {status && <p role="status">{status}</p>}
  </div>;
}
