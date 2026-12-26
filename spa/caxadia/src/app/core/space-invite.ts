/**
 * Only the tab that opened the private Space link can recover it. The sign-in
 * return URL carries a random reference, never the invitation itself.
 */
const pending = 'caxadia.pendingSpaceInvite';

export function rememberInvite(path: string, code: string): string {
  try {
    const ref = crypto.randomUUID();
    sessionStorage.setItem(
      pending,
      JSON.stringify({ path, ref, code, expires: Date.now() + 900_000 })
    );
    return ref;
  } catch {
    // When storage is blocked the user can reopen their link once signed in.
    return '';
  }
}

export function takeInvite(path: string, ref: string): string | null {
  try {
    const item = JSON.parse(sessionStorage.getItem(pending) ?? 'null');
    if (!item || item.path !== path || item.ref !== ref) return null;
    sessionStorage.removeItem(pending);
    return item.expires > Date.now() && typeof item.code === 'string' ? item.code : null;
  } catch {
    return null;
  }
}
