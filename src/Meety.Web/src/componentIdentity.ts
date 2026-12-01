/** Build identity reported by the server at /system/component-identity. */
export interface ComponentIdentity {
  component: string;
  product: string;
  version: string;
  commit: string | null;
  branch: string | null;
}

/** Fetches the server identity; resolves to null when the server is unavailable. */
export async function fetchComponentIdentity(
  signal?: AbortSignal,
): Promise<ComponentIdentity | null> {
  try {
    const response = await fetch('/system/component-identity', {
      headers: { Accept: 'application/json' },
      signal,
    });
    if (!response.ok) {
      return null;
    }
    return (await response.json()) as ComponentIdentity;
  } catch {
    return null;
  }
}

/** "v0.1.0 (abc1234567)" or "v0.1.0". */
export function formatVersion(identity: ComponentIdentity): string {
  return identity.commit ? `v${identity.version} (${identity.commit})` : `v${identity.version}`;
}
