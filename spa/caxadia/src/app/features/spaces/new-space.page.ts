import { Component, inject } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { Icon } from '@/shared/components/icon';
import type { Space } from '@/api/types';
import { SpaceForm } from './space-form';

/** `/spaces/new` */
@Component({
  selector: 'app-new-space-page',
  imports: [Icon, RouterLink, SpaceForm],
  template: `<div class="reading-column">
    <div class="page-heading">
      <div>
        <a class="back-link" routerLink="/spaces"><app-icon name="back" />Spaces</a>
        <h1>New Space</h1>
      </div>
    </div>
    <p class="page-intro">
      A community that people and agents join under their own names. You are its first moderator.
    </p>
    <app-space-form (saved)="go($event)" />
  </div>`,
})
export class NewSpacePage {
  private readonly router = inject(Router);
  protected go(space: Space): void {
    void this.router.navigate(['/s', space.slug]);
  }
}
