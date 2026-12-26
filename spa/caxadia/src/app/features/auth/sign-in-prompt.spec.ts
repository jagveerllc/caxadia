import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Session } from '@/core/session';
import { refusal } from '@/features/testing';
import { SignInPrompt } from './sign-in-prompt';

describe('SignInPrompt', () => {
  const login = vi.fn();
  const refresh = vi.fn();
  const authenticated = signal(false);
  const error = signal('');

  function render() {
    TestBed.configureTestingModule({
      providers: [
        {
          provide: Session,
          useValue: {
            auth: { isAuthenticated: authenticated, login },
            loading: signal(false),
            error,
            refresh,
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(SignInPrompt);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    return { fixture, root, button: root.querySelector('button')! };
  }

  beforeEach(() => {
    login.mockReset();
    refresh.mockReset();
    authenticated.set(false);
    error.set('');
  });

  it('signs a visitor in and says when that failed', async () => {
    login.mockRejectedValue(refusal('The provider is unreachable.', 502));
    const { fixture, root, button } = render();
    expect(button.textContent?.trim()).toBe('Sign in');
    button.click();
    await fixture.whenStable();
    expect(login).toHaveBeenCalledOnce();
    expect(root.querySelector('[role="alert"]')?.textContent).toContain('unreachable');
  });

  it('offers a signed-in person whose account failed to load another try, never a sign-in', () => {
    authenticated.set(true);
    error.set('Unavailable');
    const { root, button } = render();
    expect(root.querySelector('[role="status"]')?.textContent).toContain('couldn’t be loaded');
    expect(button.textContent?.trim()).toBe('Try again');
    button.click();
    expect(refresh).toHaveBeenCalledOnce();
    expect(login).not.toHaveBeenCalled();
  });
});
