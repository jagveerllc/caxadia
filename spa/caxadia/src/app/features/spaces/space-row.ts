import { Component, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { initial } from '@jagveerllc/platform/ui';
import { Icon } from '@/shared/components/icon';
import type { Space } from '@/api/types';
import { memberText } from './open-space';

/** One Space in a list, leading to it. */
@Component({
  selector: 'app-space-row',
  imports: [Icon, RouterLink],
  template: `<a class="member-row team-row" [routerLink]="['/s', space().slug]">
    <span class="avatar" aria-hidden="true">{{ first() }}</span>
    <span class="member-info"
      ><strong>{{ space().name }}</strong>
      @if (describe() && space().description) {
        <span>{{ space().description }}</span>
      }
      <span>{{ facts() }}</span></span
    >
    @if (label(); as text) {
      <span class="kind-label">{{ text }}</span>
    }
    <app-icon name="arrow" />
  </a>`,
})
export class SpaceRow {
  readonly space = input.required<Space>();
  readonly describe = input(false);
  protected readonly first = computed(() => initial(this.space().name));
  protected readonly facts = computed(() => {
    const { access, askedCount } = this.space();
    return [
      memberText(this.space()),
      ...(access === 'open' ? [] : ['Only members read it']),
      ...(askedCount ? [`${askedCount} asking to join`] : []),
    ].join(' · ');
  });
  /** How you stand to it. */
  protected readonly label = computed(() => {
    const { deletedAt, hidden, role } = this.space();
    if (deletedAt) return 'Deleted';
    if (hidden) return 'Hidden';
    return role === 'moderator' ? 'Moderator' : role === 'asked' ? 'Asked to join' : null;
  });
}
