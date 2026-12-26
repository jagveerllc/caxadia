import { Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ProfilePicture, type ProfileSummary } from '@jagveerllc/platform/profiles';
import { ProfileLinkPipe, ProfileNamePipe } from '@/core/profiles';

/** Someone's picture beside what they did, which opens their page. `size` is a class, such as `size-10`. */
@Component({
  selector: 'app-picture-link',
  imports: [ProfileLinkPipe, ProfileNamePipe, ProfilePicture, RouterLink],
  host: { class: 'shrink-0' },
  template: `
    @if (profile() | profileLink; as link) {
      <a
        class="block rounded-full"
        [routerLink]="link"
        [attr.aria-label]="(profile() | profileName) + ' profile'"
        ><app-profile-picture [profile]="profile()" [class]="size()"
      /></a>
    } @else {
      <app-profile-picture [profile]="profile()" [class]="size()" />
    }
  `,
})
export class PictureLink {
  readonly profile = input.required<ProfileSummary>();
  readonly size = input('size-8');
}
