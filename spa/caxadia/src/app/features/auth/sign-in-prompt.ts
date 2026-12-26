import { Component, inject, input, signal } from '@angular/core';
import { Session } from '@/core/session';
import { errorMessage } from '@jagveerllc/platform/http';

/**
 * In place of something only a signed-in person can use: a way to sign in or, when they are signed
 * in and only their account couldn't be loaded, a way to try again.
 */
@Component({
  selector: 'app-sign-in-prompt',
  template: `
    @if (session.auth.isAuthenticated()) {
      <p role="status">
        {{
          session.error()
            ? 'Your account couldn’t be loaded.'
            : 'Your account is still being set up.'
        }}
      </p>
      <button
        type="button"
        class="btn btn-secondary"
        [disabled]="session.loading()"
        (click)="session.refresh()"
      >
        Try again
      </button>
    } @else {
      <ng-content />
      <button type="button" class="btn btn-primary" (click)="signIn()">Sign in</button>
      @if (error()) {
        <p class="form-error" role="alert">{{ error() }}</p>
      }
    }
  `,
})
export class SignInPrompt {
  readonly session = inject(Session);
  readonly returnUrl = input<string>();
  readonly error = signal('');

  async signIn(): Promise<void> {
    this.error.set('');
    try {
      await this.session.auth.login(this.returnUrl());
    } catch (e) {
      this.error.set(errorMessage(e));
    }
  }
}
