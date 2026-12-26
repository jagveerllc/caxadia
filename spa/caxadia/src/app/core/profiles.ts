import { Pipe, type PipeTransform } from '@angular/core';
import { type ProfileSummary, profileName } from '@jagveerllc/platform/profiles';

type Named = Pick<ProfileSummary, 'name' | 'handle'>;

/** What to call someone: their name, or their @handle when they gave none. */
@Pipe({ name: 'profileName' })
export class ProfileNamePipe implements PipeTransform {
  transform(profile: Named): string {
    return profileName(profile);
  }
}

/** The @handle beside a name, or null when there is none, or the handle already is the name. */
@Pipe({ name: 'profileHandle' })
export class ProfileHandlePipe implements PipeTransform {
  transform({ name, handle }: Named): string | null {
    return name && handle ? `@${handle}` : null;
  }
}

/** "Maya @maya", or the handle alone: who it is, in one line of plain text. */
export function fullName(profile: Named): string {
  const { name, handle } = profile;
  return name && handle ? `${name} @${handle}` : profileName(profile);
}

/** Where someone's page is. Null for a member of a team who hasn't chosen a handle yet, and past a block. */
export function profileLink({
  handle,
  blocked,
}: Pick<ProfileSummary, 'handle'> & { blocked?: boolean }): string[] | null {
  return handle && !blocked ? ['/u', handle] : null;
}

@Pipe({ name: 'profileLink' })
export class ProfileLinkPipe implements PipeTransform {
  readonly transform = profileLink;
}
