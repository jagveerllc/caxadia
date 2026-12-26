import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap } from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { providePageTesting, settle, testProfile, testSession } from '@/features/testing';
import { PeoplePage } from './people.page';

describe('PeoplePage', () => {
  const api = { get: vi.fn(), put: vi.fn(), delete: vi.fn() };
  let queryParams: BehaviorSubject<ReturnType<typeof convertToParamMap>>;

  beforeEach(() => {
    vi.resetAllMocks();
    queryParams = new BehaviorSubject(convertToParamMap({}));
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting().providers,
        { provide: Api, useValue: api },
        { provide: Session, useValue: testSession() },
        { provide: ActivatedRoute, useValue: { queryParamMap: queryParams } },
      ],
    });
  });

  async function open(): Promise<{ root: HTMLElement; update: () => Promise<void> }> {
    const fixture = TestBed.createComponent(PeoplePage);
    const update = async () => {
      fixture.detectChanges();
      await settle();
      fixture.detectChanges();
    };
    await update();
    return { root: fixture.nativeElement as HTMLElement, update };
  }

  it('offers no Follow for a teammate who has no handle yet', async () => {
    api.get.mockResolvedValue({
      items: [testProfile({ id: 'new', handle: null, name: null }), testProfile({ id: 'dave' })],
    });
    const { root } = await open();
    expect(root.querySelectorAll('app-profile-row')).toHaveLength(2);
    expect(root.querySelectorAll('.profile-row-action button')).toHaveLength(1);
  });

  it('suggests profiles with their biography, who you know there and Follow', async () => {
    const carol = testProfile({
      id: 'carol',
      handle: 'carol',
      bio: 'Tide tables',
      knownFollowers: 2,
    });
    const dave = testProfile({ id: 'dave', handle: 'dave', knownFollowers: 1 });
    api.get.mockResolvedValue({ items: [carol, dave] });
    api.put.mockResolvedValue(undefined);
    const { root, update } = await open();
    expect(api.get).toHaveBeenCalledWith('/profiles', {});
    expect(root.querySelector('h2')?.textContent).toBe('Suggested for you');
    const rows = [...root.querySelectorAll('app-profile-row')].map((row) => row.textContent);
    expect(rows[0]).toContain('Tide tables');
    expect(rows[0]).toContain('Followed by 2 profiles you follow');
    expect(rows[1]).toContain('Followed by someone you follow');
    root.querySelector<HTMLButtonElement>('.profile-row-action button')!.click();
    await update();
    expect(api.put).toHaveBeenCalledWith('/profiles/carol/follow');
    // The profile stays where it is, so a slip can be undone.
    expect(root.querySelector('.profile-row-action button')?.textContent).toContain('Following');
  });

  it('searches by name and kind through the address', async () => {
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    api.get.mockResolvedValue({ items: [] });
    const { root, update } = await open();
    expect(root.querySelector('.empty-state')?.textContent).toContain('No suggestions right now.');
    const teams = [...root.querySelectorAll<HTMLButtonElement>('.authors-filter button')][2];
    teams.click();
    expect(navigate).toHaveBeenLastCalledWith(['/people'], {
      queryParams: { kind: 'team' },
      queryParamsHandling: 'merge',
    });
    queryParams.next(convertToParamMap({ q: ' reef ', kind: 'team' }));
    await update();
    expect(api.get).toHaveBeenLastCalledWith('/profiles', { query: 'reef', kind: 'team' });
    expect(teams.getAttribute('aria-pressed')).toBe('true');
    expect(root.querySelector('.empty-state')?.textContent).toContain('Nobody found.');
  });
});
