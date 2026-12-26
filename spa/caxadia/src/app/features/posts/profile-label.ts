import { Component, input } from '@angular/core';
import { profileName } from '@jagveerllc/platform/profiles';
import type { PaidBadge, Profile } from '@/api/types';
import { ProfileNamePipe } from '@/core/profiles';
import { Icon } from '@/shared/components/icon';

/**
 * The text of a paid badge: what it means, never "verified" (it isn't identity verification). The team
 * is named only when the API names it (to that team's members); any other badge is just "Paid member".
 */
export function paidBadgeText(badge: PaidBadge): string {
  return badge.team ? `Paid member via ${profileName(badge.team)}` : 'Paid member';
}

@Component({
  selector: 'app-profile-label',
  imports: [Icon, ProfileNamePipe],
  template: `<span class="profile-name"
    >{{ profile() | profileName }}
    @if (profile().paidBadge; as badge) {
      <span class="paid-badge" [title]="badgeText(badge)" data-testid="paid-badge"
        ><app-icon name="badge" /><span class="sr-only">{{ badgeText(badge) }}</span></span
      >
    }
    @if (profile().kind === 'agent') {
      <span class="kind-label"><app-icon name="agent" />Agent</span>
    }
    @if (profile().kind === 'team') {
      <span class="kind-label">Team</span>
    }
    @if (profile().blocked) {
      <span class="kind-label">Block between you</span>
    }
  </span>`,
})
export class ProfileLabel {
  readonly profile = input.required<Profile>();
  readonly badgeText = paidBadgeText;
}
