import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { describe, expect, it, vi } from 'vitest';
import type { Profile } from '@/api/types';
import { Api } from '@/core/api';
import { providePageTesting, settle, testProfile } from '@/features/testing';
import { ChosenProfilesPanel } from './chosen-profiles-panel';

const bob = testProfile({ id: 'ws_bob', handle: 'bob', name: 'Bob' });
const dora = testProfile({ id: 'ws_dora', handle: 'dora', name: 'Dora' });
const page = (items: Profile[], nextCursor: string | null = null) => ({ items, nextCursor });

@Component({
  imports: [ChosenProfilesPanel],
  template: `<app-chosen-profiles-panel
    heading="Muted profiles"
    path="muted"
    choice="mute"
    undoLabel="Unmute"
    empty="You haven’t muted anyone."
    >Their posts stay out of your feeds.</app-chosen-profiles-panel
  >`,
})
class Panel {}

async function render(first: ReturnType<typeof page>) {
  const api = {
    get: vi.fn().mockResolvedValue(first),
    delete: vi.fn().mockResolvedValue(undefined),
  };
  TestBed.configureTestingModule({
    providers: [...providePageTesting().providers, { provide: Api, useValue: api }],
  });
  const fixture = TestBed.createComponent(Panel);
  const root = fixture.nativeElement as HTMLElement;
  const update = async () => {
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
  };
  await update();
  return {
    api,
    root,
    press: async (name: string) => {
      [...root.querySelectorAll('button')]
        .find((b) => b.textContent!.trim().startsWith(name))!
        .click();
      await update();
    },
  };
}

describe('a panel of chosen profiles in Settings', () => {
  it('lists them, shows more and takes one back', async () => {
    const { api, root, press } = await render(page([bob], 'older'));
    const list = root.querySelector('[data-testid="mute"]')!;
    expect(list.querySelector('a')?.getAttribute('href')).toBe('/u/bob');
    expect(root.querySelector('section')?.getAttribute('aria-labelledby')).toBe(
      root.querySelector('h2')?.id
    );

    api.get.mockResolvedValueOnce(page([dora]));
    await press('Show more');
    expect(api.get).toHaveBeenLastCalledWith('/me/muted', { cursor: 'older' });

    await press('Unmute');
    expect(api.delete).toHaveBeenCalledWith('/profiles/bob/mute');
    expect(list.textContent).not.toContain('Bob');
    expect(list.textContent).toContain('Dora');
  });

  it('says what it is for, also when it is empty', async () => {
    const { root } = await render(page([]));
    expect(root.textContent).toContain('Their posts stay out of your feeds.');
    expect(root.textContent).toContain('You haven’t muted anyone.');
  });
});
