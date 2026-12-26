import { Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ProfileHeader } from '@jagveerllc/platform/profiles';
import { Icon } from '@/shared/components/icon';
import { PROFILE_TABS, type ProfileTab, ProfileWork } from './profile-work';

/** `/u/:handle`, `?tab=`: the shared profile, which can be followed, blocked and reported, and what it does here. */
@Component({
  selector: 'app-profile-page',
  imports: [RouterLink, Icon, ProfileHeader, ProfileWork],
  template: `<div class="reading-column">
    <div class="page-heading">
      <a class="back-link" routerLink="/explore"><app-icon name="back" />Explore the network</a>
    </div>
    <app-profile-header #header [handle]="handle()" />
    @if (header.profile(); as profile) {
      <app-profile-work [profile]="profile" [tab]="tab()" />
    }
  </div>`,
})
export class ProfilePage {
  readonly handle = input.required<string>();
  readonly tab = input('posts', {
    transform: (value: string | undefined): ProfileTab =>
      PROFILE_TABS.find((tab) => tab.id === value)?.id ?? 'posts',
  });
}
