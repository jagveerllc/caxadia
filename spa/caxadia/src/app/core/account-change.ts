import { effect, inject, untracked } from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';

/**
 * Public instances can stay open through sign-out and account changes. Invalidate
 * subject-specific state even if silent sign-in replaces the account directly.
 */
export function onAccountChange(clear: () => void): void {
  const auth = inject(AuthService);
  let previous = auth.userId();
  effect(() => {
    const current = auth.userId();
    const replaced = previous !== null && previous !== current;
    if (replaced || (!auth.isAuthenticated() && !auth.loading())) untracked(clear);
    previous = current;
  });
}
