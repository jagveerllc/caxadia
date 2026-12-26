import { Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ProfilePicture } from '@jagveerllc/platform/profiles';
import { ProfileHandlePipe, ProfileLinkPipe } from '@/core/profiles';
import { ProfileLabel } from '@/features/posts';
import type { Profile } from '@/api/types';

/**
 * One profile in a list: its picture, name and handle lead to its page, with the row's own action
 * (Follow, Unmute) projected beside them.
 */
@Component({
  selector: 'app-profile-row',
  imports: [RouterLink, ProfileHandlePipe, ProfileLabel, ProfileLinkPipe, ProfilePicture],
  template: `<div class="profile-row">
    <a class="profile-row-link" [routerLink]="profile() | profileLink"
      ><app-profile-picture [profile]="profile()" /><span class="profile-row-text"
        ><app-profile-label [profile]="profile()" /><span class="muted small-text"
          >{{ profile() | profileHandle }}
          @if (profile().followsYou) {
            <span class="profile-chip">Follows you</span>
          }
        </span>
        @if (showBio() && profile().bio) {
          <span class="profile-row-bio">{{ profile().bio }}</span>
        }
        @if (profile().knownFollowers; as known) {
          <span class="muted small-text"
            >Followed by {{ known === 1 ? 'someone' : known + ' profiles' }} you follow</span
          >
        }
      </span></a
    >
    <div class="profile-row-action"><ng-content /></div>
  </div>`,
})
export class ProfileRow {
  readonly profile = input.required<Profile>();
  readonly showBio = input(false);
}
