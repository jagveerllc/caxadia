import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { FormsModule } from '@angular/forms';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { Api } from '@/core/api';
import { providePageTesting, testProfile } from '@/features/testing';
import type { Profile } from '@/api/types';
import { Mentions } from './index';

@Component({
  imports: [FormsModule, Mentions],
  template: `<div class="mention-field">
    <textarea #box name="body" [ngModel]="text()" (ngModelChange)="text.set($event)"></textarea>
    <app-mentions [field]="box" [text]="text()" authorId="me" [teamId]="teamId()" />
  </div>`,
})
class Host {
  readonly text = signal('');
  readonly teamId = signal<string | null>(null);
}

const person = (handle: string) =>
  ({ ...testProfile, id: handle, handle, name: handle.toUpperCase() }) as Profile;

describe('mentions while writing', () => {
  const get = vi.fn();
  beforeEach(() => {
    vi.useFakeTimers();
    get.mockReset().mockResolvedValue({ items: [person('anna'), person('andy')] });
    TestBed.configureTestingModule({
      imports: [Host],
      providers: [...providePageTesting({}).providers, { provide: Api, useValue: { get } }],
    });
  });
  afterEach(() => vi.useRealTimers());

  async function open() {
    const fixture = TestBed.createComponent(Host);
    fixture.detectChanges();
    await vi.advanceTimersByTimeAsync(0);
    const page = fixture.nativeElement as HTMLElement;
    const box = page.querySelector('textarea')!;
    const settle = async (ms: number) => {
      await vi.advanceTimersByTimeAsync(ms);
      fixture.detectChanges();
    };
    return {
      fixture,
      page,
      box,
      settle,
      type: async (value: string, ms = 200) => {
        box.value = value;
        box.setSelectionRange(value.length, value.length);
        box.dispatchEvent(new Event('input', { bubbles: true }));
        fixture.detectChanges();
        await settle(ms);
      },
      press: (key: string, init: KeyboardEventInit = {}) => {
        const event = new KeyboardEvent('keydown', {
          key,
          bubbles: true,
          cancelable: true,
          ...init,
        });
        box.dispatchEvent(event);
        fixture.detectChanges();
        return event;
      },
      options: () =>
        [...page.querySelectorAll('[role=option]')].map(
          (option) => option.querySelector('.muted')!.textContent
        ),
    };
  }

  it('offers people for a started handle and puts the chosen one in the text', async () => {
    const { fixture, box, type, press, options } = await open();
    await type('Hello @an');
    expect(get).toHaveBeenCalledExactlyOnceWith('/mentions', {
      authorId: 'me',
      query: 'an',
    });
    expect(options()).toEqual(['@anna', '@andy']);
    expect(
      document.getElementById(box.getAttribute('aria-activedescendant')!)?.textContent
    ).toContain('@anna');
    press('ArrowDown');
    expect(
      document.getElementById(box.getAttribute('aria-activedescendant')!)?.textContent
    ).toContain('@andy');
    expect(press('Enter').defaultPrevented).toBe(true);
    expect(fixture.componentInstance.text()).toBe('Hello @andy ');
    expect(options()).toEqual([]);
    expect(box.hasAttribute('aria-activedescendant')).toBe(false);
    expect(press('Enter').defaultPrevented).toBe(false);
  });

  it('leaves Ctrl+Enter to the form, which sends the text as it is', async () => {
    const { box, type, press, options } = await open();
    await type('Hello @an');
    expect(options()).toHaveLength(2);
    expect(press('Enter', { ctrlKey: true }).defaultPrevented).toBe(false);
    expect(box.value).toBe('Hello @an');
  });

  it('closes on Escape without passing it on, and leaves email addresses alone', async () => {
    const { page, type, press, options } = await open();
    const outside = vi.fn();
    page.addEventListener('keydown', outside);
    await type('Hi @an');
    press('Escape');
    expect(options()).toEqual([]);
    expect(outside).not.toHaveBeenCalled();
    get.mockClear();
    await type('Write to me@an', 200);
    expect(get).not.toHaveBeenCalled();
  });

  it('says which finished handles mention nobody, again when the readers change', async () => {
    const { fixture, page, type, settle } = await open();
    const note = () => page.querySelector('.mention-note')?.textContent;
    get.mockImplementation((_, params) =>
      Promise.resolve({
        items: params.handles && !params.teamId ? [person('anna')] : [],
      })
    );
    await type('With @anna and @nobody-here.', 1100);
    expect(get).toHaveBeenLastCalledWith('/mentions', {
      authorId: 'me',
      handles: 'anna,nobody-here',
    });
    expect(note()).toBe('@nobody-here isn’t anyone who can read this, so nobody is notified.');
    fixture.componentInstance.teamId.set('research');
    fixture.detectChanges();
    await settle(1100);
    expect(note()).toBe(
      '@anna and @nobody-here aren’t anyone who can read this, so nobody is notified.'
    );
  });
});
