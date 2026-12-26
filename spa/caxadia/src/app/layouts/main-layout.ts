import { Component, computed, effect, inject, untracked } from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';
import { Notifications } from '@jagveerllc/platform/notifications';
import { CommandPalette, PaletteButton, SingleKeys } from '@jagveerllc/platform/palette';
import { AppShell, NavItem, UserMenuItem } from '@jagveerllc/platform/shell';
import { PageFields } from '@/core/page-fields';
import { Session } from '@/core/session';
import { shortcuts } from '@/core/shortcuts';
import { WorkspaceService } from '@/core/workspaces';
import { stepPosts } from '@/features/posts';
import { Icon, iconPath } from '@/shared/components/icon';
import { Search } from './search';

/**
 * The frame around every page. The workspace switcher chooses the **publishing identity**
 * (Personal is you, a team its team profile); the feeds are the same whichever workspace is
 * current.
 */
@Component({
  selector: 'app-main-layout',
  imports: [AppShell, CommandPalette, Icon, PaletteButton],
  host: { '(document:keydown)': 'onKey($event)' },
  template: `
    <app-shell [nav]="nav()" [userMenu]="userMenu">
      <!-- The search box with commands is for people who are signed in. Others search on Explore. -->
      @if (auth.isAuthenticated()) {
        <app-palette-button appbarTools />
      } @else {
        <button
          type="button"
          appbarTools
          class="btn btn-ghost btn-icon"
          aria-label="Search"
          data-testid="search"
          (click)="fields.search()"
        >
          <app-icon name="search" />
        </button>
      }
      <app-command-palette [nav]="nav()" [source]="search" [shortcuts]="shortcuts" />
      @if (fields.canWrite()) {
        <button
          type="button"
          appbarTools
          class="btn btn-primary btn-sm"
          data-testid="write"
          (click)="fields.write()"
        >
          <app-icon name="edit" /><span class="max-sm:sr-only">Write</span>
        </button>
      }
    </app-shell>
  `,
})
export class MainLayout {
  protected readonly auth = inject(AuthService);
  private readonly keys = inject(SingleKeys);
  private readonly session = inject(Session);
  private readonly workspaces = inject(WorkspaceService);
  private readonly notifications = inject(Notifications);
  protected readonly fields = inject(PageFields);
  protected readonly search = inject(Search);
  protected readonly shortcuts = shortcuts;

  /** Chats are kept in the workspace they were had in. */
  private readonly chat = computed(() => {
    const slug = this.workspaces.current()?.slug;
    return slug ? ['/w', slug, 'chat'] : '/chat';
  });

  protected readonly nav = computed<NavItem[]>(() => [
    // Signed out, Explore is home.
    ...(this.auth.isAuthenticated() || this.auth.loading()
      ? [{ label: 'Home', link: this.fields.home(), key: 'home', exact: true }]
      : []),
    { label: 'Explore', link: '/explore' },
    { label: 'Spaces', link: '/spaces' },
    { label: 'Articles', link: '/articles' },
    { label: 'Chat', link: this.chat() },
    { label: 'Notifications', link: '/notifications', badge: this.notifications.count() },
  ]);

  protected readonly userMenu: UserMenuItem[] = [
    { label: 'Bookmarks', link: '/bookmarks', icon: iconPath('bookmark') },
    { label: 'Teams & agents', link: '/teams', icon: iconPath('team') },
  ];

  constructor() {
    this.notifications.watch();
    effect(() => {
      // A new account has no profile until its workspaces are set up.
      if (!this.auth.isAuthenticated() || this.workspaces.status() === 'not-ready') return;
      untracked(() => void this.session.init());
    });
  }

  /** The keys that work on their own, outside text fields and dialogs. */
  protected onKey(event: KeyboardEvent): void {
    if (!this.auth.isAuthenticated()) return;
    switch (this.keys.pressed(event)) {
      case 'n':
        if (!this.fields.canWrite()) return;
        void this.fields.write();
        break;
      case '/':
        void this.fields.search();
        break;
      case 'j':
        stepPosts(1);
        break;
      case 'k':
        stepPosts(-1);
        break;
      default:
        return;
    }
    event.preventDefault();
  }
}
