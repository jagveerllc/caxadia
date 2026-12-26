import { DOCUMENT, Injectable, Injector, afterNextRender, computed, inject } from '@angular/core';
import { Router } from '@angular/router';
import { Session } from './session';
import { WorkspaceService } from './workspaces';

/** Leads to a field that a page has, such as Home's composer, from anywhere in the app. */
@Injectable({ providedIn: 'root' })
export class PageFields {
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  private readonly workspaces = inject(WorkspaceService);

  /** Home is the current workspace's: the same feed, publishing as it. */
  readonly home = computed(() => {
    const slug = this.workspaces.current()?.slug;
    return slug ? ['/w', slug] : ['/'];
  });

  readonly canWrite = computed(() => {
    const profile = this.session.profile();
    return !!profile && !profile.suspended && this.workspaces.included();
  });

  /**
   * A new post: on this page if it has the box, else on the workspace's Home. Given a workspace, always on its Home: the
   * box of another page writes as somebody else or for other readers.
   */
  async write(slug?: string): Promise<void> {
    if (slug) await this.open('post-body', ['/w', slug]);
    else if (!this.focus('post-body')) await this.open('post-body', this.home());
  }

  /** Explore's search. */
  async search(): Promise<void> {
    if (!this.focus('explore-search')) await this.open('explore-search', ['/explore']);
  }

  /** Opens the page that has the field with this id, if it isn't open, and puts the focus there. */
  private async open(id: string, page: readonly string[]): Promise<void> {
    if (this.router.url.split(/[?#]/)[0] === page.join('/')) this.focus(id);
    else if (await this.router.navigate(page))
      afterNextRender(() => this.focus(id), { injector: this.injector });
  }

  private focus(id: string): boolean {
    const field = this.document.getElementById(id);
    if (!field?.matches(':enabled') || field.closest('[hidden]')) return false;
    field.focus();
    return true;
  }
}
