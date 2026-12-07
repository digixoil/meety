import { useSyncExternalStore } from 'react';

/** The time zone planned meetings are shown and planned in: the device's, unless the visitor chose
 * another one. The choice is kept in this browser only (the server works in UTC and never needs
 * it) and is dropped when it equals the device's zone again, so a later device change is
 * followed. */

const storageKey = 'meety.timeZone';
const listeners = new Set<() => void>();

/** The device's zone (for example Europe/Stockholm); UTC when the browser does not say. */
export function deviceTimeZone(): string {
  try {
    return Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC';
  } catch {
    return 'UTC';
  }
}

export function isTimeZone(value: string): boolean {
  if (value.trim() === '') return false;
  try {
    new Intl.DateTimeFormat('en-US', { timeZone: value });
    return true;
  } catch {
    return false;
  }
}

/** The visitor's own choice, or null (none, unreadable, or storage blocked). */
export function chosenTimeZone(): string | null {
  try {
    const value = localStorage.getItem(storageKey);
    return value !== null && isTimeZone(value) ? value : null;
  } catch {
    return null;
  }
}

export function currentTimeZone(): string {
  return chosenTimeZone() ?? deviceTimeZone();
}

/** Saves a zone; null, or the device's zone, removes the choice. */
export function setTimeZone(zone: string | null): void {
  try {
    if (zone === null || zone === deviceTimeZone()) localStorage.removeItem(storageKey);
    else localStorage.setItem(storageKey, zone);
  } catch {
    // Storage blocked: the device's zone stays in use.
  }
  for (const listener of listeners) listener();
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  window.addEventListener('storage', listener);
  return () => {
    listeners.delete(listener);
    window.removeEventListener('storage', listener);
  };
}

/** The current zone; components re-render when it changes (also from another tab). */
export function useTimeZone(): string {
  return useSyncExternalStore(subscribe, currentTimeZone, currentTimeZone);
}

/** Every zone the browser knows, for the picker; the current ones are always included. */
export function timeZoneList(): string[] {
  let zones: string[] = [];
  try {
    zones = Intl.supportedValuesOf('timeZone');
  } catch {
    // Older browser: the picker still accepts a typed zone name.
  }
  return [...new Set([...zones, 'UTC', deviceTimeZone(), currentTimeZone()])].sort();
}

/** A typed or picked name as a zone: case and spaces are forgiven ("new york" → America/New_York
 * when that is the only match). Null when it is not a zone. */
export function readTimeZone(input: string, zones: string[] = timeZoneList()): string | null {
  const typed = input.trim().replaceAll(' ', '_').toLowerCase();
  if (typed === '') return null;
  const exact = zones.find((zone) => zone.toLowerCase() === typed);
  if (exact) return exact;
  const byCity = zones.filter((zone) => zone.toLowerCase().endsWith(`/${typed}`));
  if (byCity.length === 1) return byCity[0] ?? null;
  return isTimeZone(input.trim()) ? input.trim() : null;
}

/** "Europe/Stockholm (GMT+1)": the name readable, with its offset at that moment. */
export function describeTimeZone(zone: string, at: Date = new Date()): string {
  const name = zone.replaceAll('_', ' ');
  try {
    const offset = new Intl.DateTimeFormat('en-US', { timeZone: zone, timeZoneName: 'shortOffset' })
      .formatToParts(at)
      .find((part) => part.type === 'timeZoneName')?.value;
    return offset && offset !== name ? `${name} (${offset})` : name;
  } catch {
    return name;
  }
}
