import { Component, computed, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import {
  ActivatedRoute,
  NavigationEnd,
  Router,
  RouterLink,
  RouterLinkActive,
  RouterOutlet,
} from '@angular/router';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import { Announcer, ConfirmService } from '@jagveerllc/platform/ui';
import { filter } from 'rxjs';
import { Session } from '@/core/session';
import { takeInvite } from '@/core/space-invite';
import { SignInPrompt } from '@/features/auth/sign-in-prompt';
import { Icon } from '@/shared/components/icon';
import { OpenSpace, accessText, memberText } from './open-space';

/**
 * What the pages of a Space have in common (`/s/:slug`, `about`, `members` and `settings`): what it is, the way in and out, and
 * the way between them. `#invite=` is the code of a link to join.
 */
@Component({
  selector: 'app-space-layout',
  imports: [Icon, RegionDatePipe, RouterLink, RouterLinkActive, RouterOutlet, SignInPrompt],
  providers: [OpenSpace],
  template: `<div class="reading-column">
    <div class="page-heading">
      <div>
        <a class="back-link" routerLink="/spaces"><app-icon name="back" />Spaces</a>
        <h1>{{ open.space()?.name ?? 'Space' }}</h1>
      </div>
      @if (session.me() && open.space(); as space) {
        @if (open.joined()) {
          <button
            type="button"
            class="btn btn-secondary"
            [disabled]="open.busy()"
            (click)="leave()"
          >
            Leave
          </button>
        } @else if (space.role === 'asked') {
          <button
            type="button"
            class="btn btn-secondary"
            [disabled]="open.busy()"
            (click)="takeBack()"
          >
            Cancel request
          </button>
        } @else if (space.role !== 'removed' && !space.deletedAt && !space.hidden) {
          <button type="button" class="btn btn-primary" [disabled]="open.busy()" (click)="join()">
            {{ joinLabel() }}
          </button>
        }
      }
    </div>
    @if (open.error()) {
      <div class="banner error" role="alert">
        {{ open.error() }}
        <button type="button" class="quiet-button" (click)="open.load()">Try again</button>
      </div>
    }
    @if (open.space(); as space) {
      @if (space.deletedAt; as deletedAt) {
        <div class="banner">
          This Space was deleted on {{ deletedAt | regionDate: 'monthDay' }}. Only whoever it
          belongs to sees it, and can restore it for 30 days.
          <button
            type="button"
            class="btn btn-secondary"
            [disabled]="open.busy()"
            (click)="restore()"
          >
            Restore
          </button>
        </div>
      } @else if (space.hidden) {
        <div class="banner">
          A moderator hid this Space. Only whoever it belongs to sees it, and can change it.
        </div>
      }
      @if (space.description) {
        <p class="space-description">{{ space.description }}</p>
      }
      <p class="muted small-text space-facts">
        <app-icon [name]="space.access === 'open' ? 'globe' : 'lock'" />{{ access(space) }} ·
        {{ members(space) }}
      </p>
      @if (space.role === 'asked') {
        <p class="reply-limit" role="note">
          <app-icon name="clock" />A moderator has to let you in. You get a notification then.
        </p>
      } @else if (space.role === 'removed') {
        <p class="reply-limit" role="note">
          <app-icon name="lock" />A moderator removed you from this Space.
        </p>
      } @else if (!session.me() && !session.loading()) {
        <app-sign-in-prompt class="signin-prompt" [returnUrl]="open.signInReturn"
          ><p>Sign in to join.</p></app-sign-in-prompt
        >
      }
      @if (!space.deletedAt) {
        <nav class="feed-tabs team-tabs" aria-label="Space sections">
          @for (section of sections(); track section.path) {
            <a
              [routerLink]="['/s', space.slug].concat(section.path || [])"
              routerLinkActive="active"
              [routerLinkActiveOptions]="{ exact: !section.path }"
              ariaCurrentWhenActive="page"
              >{{ section.label }}</a
            >
          }
        </nav>
        @for (id of [space.id]; track id) {
          <router-outlet />
        }
      }
    } @else if (open.notFound()) {
      <div class="empty-state">
        <div class="empty-orbit"><app-icon name="group" /></div>
        <h2>This Space isn’t available.</h2>
        <p>It was deleted, or you need its link to join.</p>
        <a class="btn btn-secondary" routerLink="/spaces">Find Spaces <app-icon name="arrow" /></a>
      </div>
    } @else if (open.busy()) {
      <div class="loading-state" role="status">Loading…</div>
    }
  </div>`,
  styles: `
    .space-description {
      overflow-wrap: anywhere;
      margin-bottom: 0.6rem;
    }
    .space-facts {
      display: flex;
      align-items: center;
      gap: 0.35rem;
      margin-bottom: 0.75rem;
    }
    .space-facts app-icon {
      flex: none;
      width: 0.85rem;
      height: 0.85rem;
    }
  `,
})
export class SpaceLayout {
  protected readonly open = inject(OpenSpace);
  protected readonly session = inject(Session);
  private readonly announcer = inject(Announcer);
  private readonly confirm = inject(ConfirmService);
  protected readonly access = accessText;
  protected readonly members = memberText;

  protected readonly sections = computed(() => {
    const space = this.open.space();
    return [
      { path: '', label: 'Posts' },
      { path: 'about', label: 'About' },
      {
        path: 'members',
        label: space?.askedCount ? `Members (${space.askedCount} asking)` : 'Members',
      },
      ...(space?.canManage ? [{ path: 'settings', label: 'Settings' }] : []),
    ];
  });

  constructor() {
    const route = inject(ActivatedRoute);
    const router = inject(Router);
    const visit = () => {
      const { paramMap, queryParamMap, fragment } = route.snapshot;
      const ref = queryParamMap.get('joining');
      const code =
        new URLSearchParams(fragment ?? '').get('invite') ??
        (ref ? takeInvite(router.url.split(/[?#]/)[0], ref) : null);
      if (code !== null || queryParamMap.has('invite') || ref) {
        const clean = router.parseUrl(router.url);
        clean.fragment = null;
        delete clean.queryParams['invite'];
        delete clean.queryParams['joining'];
        void router.navigateByUrl(clean, { replaceUrl: true });
      }
      this.open.visit(
        paramMap.get('slug')!,
        code && /^[a-f0-9]{24}$/.test(code) ? code : undefined
      );
    };
    router.events
      .pipe(
        filter((event) => event instanceof NavigationEnd),
        takeUntilDestroyed()
      )
      .subscribe(visit);

    // On a direct link the shell may not mount this outlet until navigation has finished.
    // During navigation, wait for the final URL before removing an invitation from it.
    if (!router.currentNavigation()) visit();
  }

  protected joinLabel(): string {
    const space = this.open.space()!;
    return space.access === 'open' || this.open.invited || space.canManage ? 'Join' : 'Ask to join';
  }

  protected async join(): Promise<void> {
    if (await this.open.join())
      this.announcer.announce(
        this.open.joined() ? `You are in ${this.open.space()!.name}.` : 'You asked to join.'
      );
  }

  protected async leave(): Promise<void> {
    const space = this.open.space()!;
    const confirmed = await this.confirm.ask({
      title: `Leave ${space.name}?`,
      message:
        space.access === 'open'
          ? 'What you wrote stays there. You can join again.'
          : 'What you wrote stays there. Somebody has to let you in to join again.',
      confirmLabel: 'Leave',
    });
    if (confirmed && (await this.open.leave())) this.announcer.announce(`You left ${space.name}.`);
  }

  protected async takeBack(): Promise<void> {
    if (await this.open.leave()) this.announcer.announce('You no longer ask to join.');
  }

  protected async restore(): Promise<void> {
    if (await this.open.restore()) this.announcer.announce('Restored.');
  }
}
